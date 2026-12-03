using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Popups;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.GameTicking;
using Content.Shared.Interaction;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PersonalStorage;

[RegisterComponent]
public sealed partial class RecoveryShipIdentityComponent : Component
{
    [DataField] public Guid Identity;
    [DataField("owner")] public Guid Account;
    [DataField] public int Profile;
    [DataField] public long Revision;
    public bool InFlight;
    public bool SetupComplete;
    public bool PublicationComplete;
    public EntityUid? DeedCard;
}

[RegisterComponent]
public sealed partial class RecoveryShipVoucherComponent : Component
{
    [DataField] public Guid User;
    [DataField] public Guid Run;
    [DataField] public Guid Ship;
    [DataField] public Guid Claim;
}

/// <summary>Action-driven vessel model ledger. Never serializes an active shuttle grid.</summary>
public sealed partial class CrashShipRecoverySystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private CrashRecoverySystem _recovery = default!;
    [Dependency] private ParkingSystem _parking = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private StationSystem _stations = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;
    private readonly Queue<(Guid Run, Func<Task> Write)> _writes = new();
    private Task? _write;
    private TimeSpan _retry;
    private readonly Dictionary<Guid, EntityUid> _candidates = new();
    private readonly HashSet<Guid> _reading = new(), _redeeming = new();
    private readonly HashSet<(Guid, Guid)> _issued = new();
    private readonly Dictionary<Guid, TimeSpan> _readRetry = new();
    private readonly Dictionary<Guid, EntityUid> _liveShips = new();
    private readonly Dictionary<Guid, RecoveryShipModel[]> _preparedVouchers = new();
    private readonly HashSet<Guid> _voucherReadyNotified = new();
    [Dependency] private Content.Server.Chat.Managers.IChatManager _recoveryChat = default!;
    private bool _ending;
    private string Scope => _cfg.GetCVar(RecoveryCVars.Scope);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(ev => { _ending = false; _candidates[ev.Player.UserId.UserId] = ev.Mob; });
        SubscribeLocalEvent<RecoveryShipVoucherComponent, AfterInteractEvent>(OnVoucher);
        SubscribeLocalEvent<RecoveryShipIdentityComponent, EntityTerminatingEvent>(OnDestroyed);
        SubscribeLocalEvent<ShipOwnershipChangedEvent>(ev =>
        {
            if (TryComp<RecoveryShipIdentityComponent>(ev.Ship, out var identity) && !identity.InFlight && ev.Session.AttachedEntity is { } actor)
                Register(ev.Ship, actor);
        });
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => { _ending = true; _issued.Clear(); _candidates.Clear(); _readRetry.Clear(); _liveShips.Clear(); _preparedVouchers.Clear(); _voucherReadyNotified.Clear(); });
    }

    public override void Shutdown() { _ending = true; base.Shutdown(); }

    /// <summary>Called after parking has assigned its authoritative model/provenance.</summary>
    public void Register(EntityUid grid, EntityUid actor)
    {
        if (_ending || _recovery.RunIdentity == Guid.Empty || !TryComp<RecoveryBodyComponent>(actor, out var body) ||
            !TryComp<ActorComponent>(actor, out var session) || body.User != session.PlayerSession.UserId.UserId ||
            !TryComp<ParkingShuttleComponent>(grid, out var parked) || !TryComp<VesselComponent>(grid, out var vessel)) return;
        var identity = EnsureComp<RecoveryShipIdentityComponent>(grid);
        if (identity.InFlight) return;
        if (identity.Identity == Guid.Empty)
            identity.Identity = TryComp<RecoveryIdentityComponent>(grid, out var paid) && paid.Identity != Guid.Empty ? paid.Identity : Guid.NewGuid();
        var previousOwner = identity.Account;
        identity.Account = body.User; identity.Profile = body.Profile;
        parked.OwnerAccount = body.User; parked.ParkingProfile = body.Profile; parked.ParkingCharacter = body.Slot;
        _liveShips[identity.Identity] = grid;
        var run = _recovery.RunIdentity; var scope = Scope;
        var model = new RecoveryShipModel(identity.Identity, body.User, body.Profile, vessel.VesselId,
            Name(grid), parked.OriginFaction, parked.PurchasedWithVoucher, parked.Identity, run,
            Revision: ++identity.Revision, OriginalPrice: parked.OriginalPrice, PreviousOwner: previousOwner);
        _writes.Enqueue((run, async () => { await _db.RegisterCrashShipAsync(scope, run, model); }));
    }

    private void OnDestroyed(Entity<RecoveryShipIdentityComponent> entity, ref EntityTerminatingEvent args)
    {
        // A native parking appraisal/load can contain the same serialized identity. Only the
        // authoritative grid adopted by an ownership/publication action may revoke the model.
        if (_liveShips.GetValueOrDefault(entity.Comp.Identity) != entity.Owner) return;
        _liveShips.Remove(entity.Comp.Identity);
        if (_ending || _recovery.RunIdentity == Guid.Empty) return;
        var state = TryComp<ParkingShuttleComponent>(entity, out var parked) && parked.Parked ? "parked" : "deleted";
        var run = _recovery.RunIdentity; var scope = Scope; var owner = entity.Comp.Account;
        var identity = entity.Comp.Identity; var revision = ++entity.Comp.Revision;
        _writes.Enqueue((run, () => _db.ChangeCrashShipStateAsync(scope, run, owner, identity, state, revision)));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        UpdateSetups();
        UpdateCash();
        if (_write is { IsCompleted: true })
        {
            try { _write.GetAwaiter().GetResult(); _writes.Dequeue(); }
            catch (Exception error) { Log.Warning($"Ship ledger acknowledgement pending: {error.Message}"); _retry = _timing.RealTime + TimeSpan.FromSeconds(5); }
            _write = null;
        }
        if (_write == null && _timing.RealTime >= _retry && _writes.TryPeek(out var next))
        {
            if (next.Run != _recovery.RunIdentity) _writes.Dequeue();
            else _write = next.Write();
        }
        foreach (var (user, actor) in _candidates.Take(2).ToArray())
        {
            if (TerminatingOrDeleted(actor)) { _candidates.Remove(user); continue; }
            if (!_recovery.ExternalDeliveriesReady || !HasComp<RecoveryBodyComponent>(actor) || _readRetry.GetValueOrDefault(user) > _timing.RealTime) continue;
            if (_preparedVouchers.ContainsKey(user) && !_recovery.CanDeliverCompensation(actor)) continue;
            if (_reading.Add(user)) _ = Issue(actor, user);
        }
    }

    private async Task Issue(EntityUid actor, Guid user)
    {
        var run = _recovery.RunIdentity; var scope = Scope;
        try
        {
            if (_issued.Contains((user, run))) { RequestPendingCash(actor, user); _candidates.Remove(user); return; }
            if (!_preparedVouchers.TryGetValue(user, out var models))
            {
                models = await _db.GetCrashShipsAsync(scope, run, user, []);
                var witness = await _parking.CrashWitnessAsync(user, models.Select(m => m.ParkingIdentity).Distinct().ToArray());
                models = await _db.GetCrashShipsAsync(scope, run, user, witness.Stored, retired: witness.Retired);
                if (_ending || run != _recovery.RunIdentity) return;
                _preparedVouchers[user] = models;
            }
            if (!_recovery.ExternalDeliveriesReady || run != _recovery.RunIdentity || TerminatingOrDeleted(actor)) return;
            if (models.Any(m => m.State == "voucher") && _voucherReadyNotified.Add(user) && TryComp<ActorComponent>(actor, out var recipient))
                _recoveryChat.DispatchServerMessage(recipient.PlayerSession, Loc.GetString("dl-recovery-ship-voucher-ready"));
            if (!_recovery.CanDeliverCompensation(actor)) return;
            foreach (var model in models.Where(m => m.State == "voucher"))
            {
                var uid = Spawn("DLRecoveryShipVoucher", Transform(actor).Coordinates);
                var voucher = Comp<RecoveryShipVoucherComponent>(uid);
                voucher.User = user; voucher.Run = run; voucher.Ship = model.Identity; voucher.Claim = model.Claim;
                EntityManager.System<MetaDataSystem>().SetEntityName(uid, Loc.GetString("dl-storage-ship-voucher-name", ("model", model.Name)));
            }
            RequestPendingCash(actor, user);
            _issued.Add((user, run)); _candidates.Remove(user);
            _preparedVouchers.Remove(user);
        }
        catch (Exception error) { Log.Warning($"Ship compensation lookup pending: {error.Message}"); _readRetry[user] = _timing.RealTime + TimeSpan.FromSeconds(5); }
        finally { _reading.Remove(user); }
    }

    private void Say(EntityUid actor, string key) { if (!TerminatingOrDeleted(actor)) _popup.PopupEntity(Loc.GetString(key), actor, actor); }

    private async void OnVoucher(EntityUid uid, RecoveryShipVoucherComponent voucher, AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } console || !HasComp<ShipyardConsoleComponent>(console) ||
            !TryComp<ActorComponent>(args.User, out var actor) || !TryComp<RecoveryBodyComponent>(args.User, out var body) ||
            !_interaction.InRangeUnobstructed(args.User, console) || !_recovery.ExternalDeliveriesReady) return;
        args.Handled = true;
        if (voucher.User != actor.PlayerSession.UserId.UserId || voucher.User != body.User || voucher.Run != _recovery.RunIdentity)
        { Say(args.User, "dl-storage-invalid-voucher"); return; }
        if (!_redeeming.Add(voucher.Ship)) { Say(args.User, "dl-storage-busy"); return; }
        var user = args.User; var session = actor.PlayerSession; var run = voucher.Run; var scope = Scope;
        var operation = Guid.NewGuid(); ShipyardSystem.PreparedShuttle? prepared = null; Task<bool>? authorization = null;
        try
        {
            var model = (await _db.GetCrashShipsAsync(scope, run, voucher.User, [])).SingleOrDefault(m => m.Identity == voucher.Ship);
            if (model == null || model.State != "voucher" || model.Claim != voucher.Claim ||
                !_prototypes.TryIndex<VesselPrototype>(model.Vessel, out var vessel) || _stations.GetOwningStation(console) is not { } station)
                throw new InvalidOperationException("storage_invalid_voucher");
            var destinationProfile = body.Profile;
            model = model with { Profile = destinationProfile };
            var removal = _recovery.ConsumedItems([uid]) ?? throw new InvalidOperationException("storage_run_closed");
            bool Valid() => !_ending && _recovery.RunIdentity == run && session.AttachedEntity == user &&
                !TerminatingOrDeleted(uid) && !TerminatingOrDeleted(console) && !TerminatingOrDeleted(user) && _interaction.InRangeUnobstructed(user, console);
            async Task<bool> Authorize(ShipyardSystem.PreparedShuttle ready)
            {
                prepared = ready;
                await Setup(ready.Grid, user, console, model, vessel);
                // Retry the same operation after an ambiguous transport error; never lose the pending claim.
                await Retry(() => _db.BeginCrashShipRedemptionAsync(scope, run, voucher.User, voucher.Ship, voucher.Claim, operation, removal), run);
                return true;
            }
            async void Finished()
            {
                try
                {
                    if (prepared?.AuthorizationTask != null) await prepared.AuthorizationTask;
                    if (prepared?.AuthorizationAccepted != true && prepared?.AuthorizationTask?.IsCompletedSuccessfully != true) return;
                    var published = prepared.Published && !TerminatingOrDeleted(prepared.Grid);
                    if (published)
                    {
                        _liveShips[model.Identity] = prepared.Grid;
                        await Retry(() =>
                        {
                            if (!TerminatingOrDeleted(prepared.Grid)) _shipyard.CompleteCrashCompensation(prepared.Grid, user, console, model, vessel);
                            return Task.CompletedTask;
                        }, run);
                    }
                    var parking = published && !TerminatingOrDeleted(prepared.Grid) ? Comp<ParkingShuttleComponent>(prepared.Grid).Identity : Guid.Empty;
                    await Retry(() => _db.FinishCrashShipRedemptionAsync(scope, run, voucher.User, voucher.Ship, operation, parking, published,
                        profile: destinationProfile), run);
                    if (published)
                    {
                        if (!TerminatingOrDeleted(prepared.Grid)) Comp<RecoveryShipIdentityComponent>(prepared.Grid).InFlight = false;
                        _recovery.Persisted([uid]); if (!TerminatingOrDeleted(uid)) Del(uid);
                        Say(user, "dl-storage-ship-restored");
                    }
                }
                catch (Exception error) { Log.Error($"Ship compensation retained pending claim {operation}: {error}"); Say(user, "dl-storage-error"); }
                finally { _redeeming.Remove(voucher.Ship); }
            }
            if (!_shipyard.TryQueuePurchaseShuttle(station, vessel.ShuttlePath, Valid,
                    ready => { prepared = ready; }, Finished, ready => authorization = Authorize(ready)))
            { _redeeming.Remove(voucher.Ship); Say(user, "dl-storage-busy"); }
            else Say(user, "dl-storage-working");
        }
        catch (Exception error) { _redeeming.Remove(voucher.Ship); Log.Warning($"Ship voucher rejected: {error.Message}"); Say(user, "dl-storage-invalid-voucher"); }
    }

    private async Task Retry(Func<Task> action, Guid run)
    {
        while (_recovery.RunIdentity == run && !_ending)
        {
            try { await action(); return; }
            catch (InvalidOperationException error) when (error.Message.StartsWith("storage_")) { throw; }
            catch (Exception error) { Log.Warning($"Ship durable acknowledgement pending: {error.Message}"); await Task.Delay(2000); }
        }
        throw new InvalidOperationException("storage_run_closed");
    }
}
