using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Mapping;
using Content.Server._DeepLagoon.Performance;
using Content.Server._Mono.ShipRepair;
using Content.Server.Shuttles.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared.Station.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Player;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;
using PreparationClock = System.Diagnostics.Stopwatch;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    private static readonly TimeSpan PreparationBudget = TimeSpan.FromMilliseconds(3);
    private readonly Queue<ShuttlePreparation> _shuttlePreparations = new();
    private readonly Queue<(EntityUid Map, IEnumerator<EntityUid> Entities)> _preparationGarbage = new();
    private readonly HashSet<EntityUid> _preparingConsoles = new(), _preparingBuyers = new(), _preparingCards = new();
    private ShuttlePreparation? _activePreparation;
    public int PendingShuttlePreparations => _shuttlePreparations.Count + (_activePreparation == null ? 0 : 1);

    /// <summary>The callback must retain a successfully paid/admin-created grid.</summary>
    public sealed class PreparedShuttle
    {
        public EntityUid Grid { get; internal set; }
        public bool RetainGrid { get; set; }
        public bool Published { get; internal set; }
        public bool AuthorizationAccepted { get; internal set; }
        public Task<bool>? AuthorizationTask { get; internal set; }
    }

    private sealed class ShuttlePreparation(EntityUid station, ResPath file, Func<bool> valid,
        Action<PreparedShuttle> complete, Action? finished, Func<PreparedShuttle, Task<bool>>? beforePublish)
    {
        public readonly EntityUid Station = station;
        public readonly ResPath File = file;
        public readonly Func<bool> Valid = valid;
        public readonly Action<PreparedShuttle> Complete = complete;
        public readonly Action? Finished = finished;
        public readonly Func<PreparedShuttle, Task<bool>>? BeforePublish = beforePublish;
        public readonly PreparedShuttle Result = new();
        public readonly long Started = PreparationClock.GetTimestamp();
        public EntityUid? Map;
        public EntityUid? DestinationMap;
        public MapLoaderSystem.IncrementalGridLoad? Load;
        public IEnumerator<bool>? Steps;
        public double AppraisedValue, MaximumStepMs;
        public bool Notified;
        public bool Prepared;
    }

    /// <summary>Queues an unpaid preparation. All ECS work stays on the game thread.
    /// The finished callback runs once on either completion or cancellation.</summary>
    public bool TryQueuePurchaseShuttle(EntityUid station, ResPath file, Func<bool> valid,
        Action<PreparedShuttle> complete, Action? finished = null, Func<PreparedShuttle, Task<bool>>? beforePublish = null)
    {
        if (!_enabled || PendingShuttlePreparations >= 8 || !HasComp<StationDataComponent>(station) || !valid())
            return false;
        _shuttlePreparations.Enqueue(new(station, file, valid, complete, finished, beforePublish));
        return true;
    }

    private IEnumerable<bool> PrepareShuttle(ShuttlePreparation work)
    {
        var staging = _mapManager.CreateMap(out var stagingId, runMapInit: false);
        work.Map = staging;
        _mapManager.SetPaused(stagingId, true);
        var load = work.Load = _mapLoader.BeginIncrementalGridLoad(stagingId, work.File, allowPostMapInit: true);
        while (load.MoveNext()) yield return true;
        if (load.Grid is not { } grid || !HasComp<ShuttleComponent>(grid))
            throw new InvalidOperationException($"{work.File} is not a shuttle grid.");
        work.Result.Grid = grid;
        GridMapSourceExtensions.Record(grid, work.File);
        yield return true;

        var children = Transform(grid).ChildEnumerator;
        var childSnapshot = new List<EntityUid>(Transform(grid).ChildCount);
        while (children.MoveNext(out var child)) childSnapshot.Add(child);
        foreach (var child in childSnapshot)
        {
            if (TerminatingOrDeleted(child)) continue;
            work.AppraisedValue += _pricing.GetPriceConditional(child);
            yield return true;
        }
        foreach (var step in EntityManager.System<ShipRepairSystem>().GenerateRepairDataSteps(grid))
            yield return step;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        UpdateCrashSales();
        var started = PreparationClock.GetTimestamp();
        var steps = 0;
        while (_preparationGarbage.TryPeek(out var garbage) && steps++ < 64 && PreparationClock.GetElapsedTime(started) < PreparationBudget)
        {
            if (!garbage.Entities.MoveNext()) { garbage.Entities.Dispose(); _preparationGarbage.Dequeue(); continue; }
            var entity = garbage.Entities.Current;
            if (!TerminatingOrDeleted(entity) && (!TryComp<TransformComponent>(entity, out var xform) || xform.MapUid != garbage.Map))
                QueueDel(entity);
        }

        while (steps++ < 512 && PreparationClock.GetElapsedTime(started) < PreparationBudget)
        {
            if (_activePreparation == null && !_shuttlePreparations.TryDequeue(out _activePreparation))
                break;
            var work = _activePreparation;
            try
            {
                if (!_enabled || TerminatingOrDeleted(work.Station) || !work.Valid()
                    || PreparationClock.GetElapsedTime(work.Started) > TimeSpan.FromMinutes(2))
                {
                    FinishPreparation(work, false);
                    continue;
                }
                if (!work.Prepared)
                {
                    work.Steps ??= PrepareShuttle(work).GetEnumerator();
                    var stepAt = PreparationClock.GetTimestamp();
                    var more = work.Steps.MoveNext();
                    work.MaximumStepMs = Math.Max(work.MaximumStepMs, PreparationClock.GetElapsedTime(stepAt).TotalMilliseconds);
                    if (more)
                    {
                        if (work.Load is { Completed: false, Phase: GridLoadPhase.Read }) break;
                        continue;
                    }
                    work.Prepared = true;
                }
                if (work.BeforePublish != null)
                {
                    work.Result.AuthorizationTask ??= work.BeforePublish(work.Result);
                    if (!work.Result.AuthorizationTask.IsCompleted) break;
                    if (!work.Result.AuthorizationTask.GetAwaiter().GetResult())
                    { FinishPreparation(work, false); continue; }
                    if (!work.Result.AuthorizationAccepted)
                    {
                        work.Result.AuthorizationAccepted = true;
                        // Observe cancellation again on the next update after the durable claim.
                        // No simulation thread waits/spins on the database or authorization task.
                        break;
                    }
                }

                // No yield between this final validation, publication and payment.
                if (!work.Valid() || !TryComp<StationDataComponent>(work.Station, out var station)
                    || _station.GetLargestGrid((work.Station, station)) is not { } target)
                { FinishPreparation(work, false); continue; }
                var publishAt = PreparationClock.GetTimestamp();
                var publishGc = GC.GetTotalPauseDuration();
                SetupShipyardIfNeeded();
                var grid = work.Result.Grid;
                work.DestinationMap = Transform(target).MapUid;
                var shipyard = _map.GetMap(ShipyardMap!.Value);
                _transform.SetCoordinates(grid, new EntityCoordinates(shipyard, new Vector2(500f + _shuttleIndex, 1f)));
                work.Result.Published = work.BeforePublish == null;
                // A committed entitlement now owns a real grid. Later publication/setup errors
                // retain it for the caller's idempotent completion rather than consuming the claim.
                _shuttleIndex += Comp<MapGridComponent>(grid).LocalAABB.Width + ShuttleSpawnBuffer;
                var bought = new ShipBoughtEvent(RepairSnapshotPrepared: true);
                RaiseLocalEvent(grid, bought);
                _shuttle.TryFTLDock(grid, Comp<ShuttleComponent>(grid), target);
                if (work.BeforePublish != null)
                {
                    // TryFTLDock returns false for a successful proximity fallback too. The
                    // authoritative publication witness is adoption by the destination map.
                    if (work.DestinationMap == null || Transform(grid).MapUid != work.DestinationMap)
                    { FinishPreparation(work, false); continue; }
                    work.Result.Published = true; work.Result.RetainGrid = true;
                }
                var publishMs = PreparationClock.GetElapsedTime(publishAt).TotalMilliseconds;
                var publishGcMs = (GC.GetTotalPauseDuration() - publishGc).TotalMilliseconds;
                EntityManager.DiagnosticWorkTiming?.Invoke("shipyard.prepare.publish", PreparationClock.GetTimestamp() - publishAt, 1);
                var commitAt = PreparationClock.GetTimestamp();
                var commitGc = GC.GetTotalPauseDuration();
                work.Complete(work.Result);
                var commitMs = PreparationClock.GetElapsedTime(commitAt).TotalMilliseconds;
                Log.Info($"Shipyard preparation: file={work.File} retained={work.Result.RetainGrid} " +
                    $"wall_ms={PreparationClock.GetElapsedTime(work.Started).TotalMilliseconds:F1} max_step_ms={work.MaximumStepMs:F2} " +
                    $"loader_max_ms={work.Load!.MaximumStepMilliseconds:F2} loader_phase={work.Load.MaximumStepPhase} " +
                    $"loader_gc_ms={work.Load.MaximumStepGcPauseMilliseconds:F2} publish_ms={publishMs:F2} publish_gc_ms={publishGcMs:F2} commit_ms={commitMs:F2} " +
                    $"commit_gc_ms={(GC.GetTotalPauseDuration() - commitGc).TotalMilliseconds:F2} appraisal={work.AppraisedValue:F2}");
                FinishPreparation(work, work.Result.RetainGrid);
            }
            catch (Exception error)
            {
                if (work.Result.AuthorizationAccepted && work.DestinationMap is { } destination &&
                    !TerminatingOrDeleted(work.Result.Grid) && Transform(work.Result.Grid).MapUid == destination)
                { work.Result.Published = true; work.Result.RetainGrid = true; }
                Log.Error($"Shuttle preparation failed for {work.File}: {error}");
                FinishPreparation(work, work.Result.RetainGrid);
            }
        }
    }

    private void FinishPreparation(ShuttlePreparation work, bool retained)
    {
        _activePreparation = null;
        work.Steps?.Dispose(); work.Load?.Dispose();
        var removal = EntityManager.System<StagedMapDeletionSystem>();
        if (!retained && work.Load is { Completed: false } load && work.Map is { } incomplete)
            _preparationGarbage.Enqueue((incomplete, load.Entities.GetEnumerator()));
        if (!retained && work.Load?.Grid is { } grid && !TerminatingOrDeleted(grid)
            && Transform(grid).MapUid != work.Map)
        {
            // A rejected payment must not leave an active FTL shuttle while its
            // branches are retired. Return it to its own paused staging map.
            if (work.Map is { } privateMap && !TerminatingOrDeleted(privateMap))
                _transform.SetCoordinates(grid, new EntityCoordinates(privateMap, Vector2.Zero));
            else
                removal.Queue(grid);
        }
        if (work.Map is { } map) removal.Queue(map);
        if (!work.Notified)
        {
            work.Notified = true;
            work.Finished?.Invoke();
        }
    }

    private void CancelShuttlePreparations()
    {
        if (_activePreparation is { } active) FinishPreparation(active, active.Result.RetainGrid);
        while (_shuttlePreparations.TryDequeue(out var work)) FinishPreparation(work, false);
        _preparingConsoles.Clear(); _preparingBuyers.Clear(); _preparingCards.Clear();
    }

    private void CommitPhase(string name, ref long started)
    {
        var now = PreparationClock.GetTimestamp();
        EntityManager.DiagnosticWorkTiming?.Invoke(name, now - started, 1);
        var milliseconds = PreparationClock.GetElapsedTime(started, now).TotalMilliseconds;
        if (milliseconds >= 10)
            Log.Info($"Slow shipyard commit phase: phase={name} elapsed_ms={milliseconds:F2}");
        started = now;
    }

    private bool QueueConsoleShuttle(EntityUid console, ShipyardConsoleComponent component,
        ShipyardConsolePurchaseMessage args, EntityUid buyer, EntityUid card, EntityUid station, ResPath file, int quote)
    {
        if (_preparingConsoles.Contains(console) || _preparingBuyers.Contains(buyer) || _preparingCards.Contains(card)
            || !TryComp<ActorComponent>(buyer, out var actor))
            return false;
        var session = actor.PlayerSession;
        var request = new ShipyardConsolePurchaseMessage(args.Vessel, args.ExpectedPrice) { Actor = buyer, UiKey = args.UiKey };
        bool Valid() => _enabled && !TerminatingOrDeleted(console) && !TerminatingOrDeleted(buyer) && !TerminatingOrDeleted(card)
            && session.Channel.IsConnected && session.AttachedEntity == buyer && TryComp<ActorComponent>(buyer, out var currentActor)
            && currentActor.PlayerSession == session && TryComp<ShipyardConsoleComponent>(console, out var current) && current == component
            && component.TargetIdSlot.ContainerSlot?.ContainedEntity == card && _station.GetOwningStation(console) == station
            && _ui.IsUiOpen(console, request.UiKey, buyer);
        void Release() { _preparingConsoles.Remove(console); _preparingBuyers.Remove(buyer); _preparingCards.Remove(card); }
        _preparingConsoles.Add(console); _preparingBuyers.Add(buyer); _preparingCards.Add(card);
        if (TryQueuePurchaseShuttle(station, file, Valid,
                ready => PurchaseShuttle(console, component, request, refreshed: true, ready, quote), Release))
            return true;
        Release();
        return false;
    }
}
