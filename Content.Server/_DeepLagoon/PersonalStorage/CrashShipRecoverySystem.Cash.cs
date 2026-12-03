using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server.Database;
using Content.Server.Stack;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using System.Numerics;

namespace Content.Server._DeepLagoon.PersonalStorage;

public sealed partial class CrashShipRecoverySystem
{
    private sealed class CashDelivery(EntityUid actor, RecoveryShipSale sale, Guid run)
    {
        public EntityUid Actor = actor;
        public EntityCoordinates Original;
        public readonly RecoveryShipSale Sale = sale;
        public readonly Guid Run = run;
        public EntityUid? Map, Cash;
        public Task? Waiting;
        public IEnumerator<bool> Steps = default!;
        public bool Committed;
    }
    private readonly Dictionary<Guid, CashDelivery> _cashDeliveries = new();
    private readonly HashSet<Guid> _cashReading = new();

    public async void RequestPendingCash(EntityUid actor, Guid user)
    {
        foreach (var delivery in _cashDeliveries.Values)
            if (delivery.Sale.User == user && TerminatingOrDeleted(delivery.Actor)) delivery.Actor = actor;
        if (!_cashReading.Add(user)) return;
        try
        {
            var run = _recovery.RunIdentity;
            var sales = await _db.PendingCrashShipCashAsync(Scope, run, user);
            foreach (var sale in sales)
            {
                if (_ending || run != _recovery.RunIdentity || TerminatingOrDeleted(actor)) return;
                if (_cashDeliveries.ContainsKey(sale.Operation)) continue;
                var work = new CashDelivery(actor, sale, run); work.Steps = CashSteps(work).GetEnumerator();
                _cashDeliveries.Add(sale.Operation, work);
            }
        }
        catch (Exception error) { Log.Warning($"Ship cash outbox lookup pending: {error.Message}"); }
        finally { _cashReading.Remove(user); }
    }

    private IEnumerable<bool> CashSteps(CashDelivery work)
    {
        var maps = EntityManager.System<MapSystem>();
        var transform = EntityManager.System<SharedTransformSystem>();
        var parent = Transform(work.Actor).GridUid ?? Transform(work.Actor).MapUid ?? EntityUid.Invalid;
        if (!parent.IsValid()) throw new InvalidOperationException("storage_delivery_unavailable");
        work.Original = new EntityCoordinates(parent, Vector2.Transform(transform.GetWorldPosition(work.Actor), transform.GetInvWorldMatrix(parent)));
        work.Map = maps.CreateMap(out var mapId, runMapInit: false); maps.SetPaused(mapId, true);
        var stack = EntityManager.System<StackSystem>().Spawn(checked((int)work.Sale.Amount),
            _prototypes.Index<StackPrototype>("Credit"), new EntityCoordinates(work.Map.Value, 0, 0));
        work.Cash = stack; maps.InitializeMap(work.Map.Value, unpause: false);
        RecoveryExternal? delivery = null;
        foreach (var step in _recovery.CaptureExternalDeliverySteps(work.Sale.User, work.Sale.Profile, [stack], value => delivery = value)) yield return step;
        if (delivery == null) throw new InvalidOperationException("storage_invalid_recovery");
        var scope = Scope;
        while (!_recovery.CanDeliverCompensation(work.Actor)) yield return true;
        while (!work.Committed)
        {
            if (_ending || work.Run != _recovery.RunIdentity) throw new InvalidOperationException("storage_run_closed");
            var commit = _db.CompleteCrashShipCashAsync(scope, work.Run, work.Sale.User, work.Sale.Operation, delivery);
            work.Waiting = commit; yield return true;
            Exception? failure = null;
            try { commit.GetAwaiter().GetResult(); work.Committed = true; }
            catch (Exception error) { failure = error; }
            if (failure is InvalidOperationException business && business.Message.StartsWith("storage_")) throw business;
            if (failure != null)
            {
                Log.Warning($"Ship cash acknowledgement pending: {failure.Message}");
                var retry = _timing.RealTime + TimeSpan.FromSeconds(2);
                while (_timing.RealTime < retry) yield return true;
            }
        }
        _recovery.AcceptExternalDelivery(delivery, [stack]);
        while (!TerminatingOrDeleted(work.Actor) && !_recovery.CanDeliverCompensation(work.Actor)) yield return true;
        while (TerminatingOrDeleted(work.Actor) && TerminatingOrDeleted(work.Original.EntityId))
        {
            if (_ending || work.Run != _recovery.RunIdentity) throw new InvalidOperationException("storage_run_closed");
            yield return true; // A new body can adopt this same in-flight delivery; never manufacture another graph.
        }
        if (!TerminatingOrDeleted(work.Actor)) transform.DropNextTo(stack, work.Actor);
        else { transform.SetCoordinates(stack, work.Original); transform.AttachToGridOrMap(stack); }
        _recovery.ExternalDeliveryPublished(stack);
        Del(work.Map.Value); work.Map = null;
    }

    private void UpdateCash()
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (id, work) in _cashDeliveries.ToArray())
        {
            if (work.Waiting is { IsCompleted: false }) continue;
            try
            {
                for (var step = 0; step < 16 && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < 1; step++)
                {
                    if (work.Steps.MoveNext()) { if (work.Waiting is { IsCompleted: false }) break; continue; }
                    work.Steps.Dispose(); _cashDeliveries.Remove(id); break;
                }
            }
            catch (Exception error)
            {
                Log.Error($"Ship cash delivery retained durable recovery/outbox: {error}");
                // On a committed but disconnected delivery keep the bridge entity for ordinary
                // recovery, rather than deleting the only physical value after consumption.
                if (!work.Committed && work.Map is { } map && !TerminatingOrDeleted(map)) Del(map);
                work.Steps.Dispose(); _cashDeliveries.Remove(id);
            }
        }
    }
}
