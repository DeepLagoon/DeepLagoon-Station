using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Popups;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Components;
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
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;
    private readonly Queue<(Guid Run, Func<Task> Write)> _writes = new();
    private Task? _write;
    private TimeSpan _retry;
    private readonly Dictionary<Guid, EntityUid> _candidates = new();
    private readonly Dictionary<Guid, EntityUid> _liveShips = new();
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
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => { _ending = true; _candidates.Clear(); _liveShips.Clear(); });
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
            if (!_recovery.InsuranceEnabled || !_recovery.ExternalDeliveriesReady || !HasComp<RecoveryBodyComponent>(actor)) continue;
            // Ship compensation is requested explicitly through Bot. Existing sale cash
            // receipts remain deliverable, but login must not issue a ship/voucher/place.
            if (!_recovery.CanDeliverCompensation(actor)) continue;
            RequestPendingCash(actor, user);
            _candidates.Remove(user);
        }
    }

    // Legacy physical vouchers cannot bypass the manual, account-owned compensation ledger.
    private void OnVoucher(EntityUid uid, RecoveryShipVoucherComponent voucher, AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target || !HasComp<ShipyardConsoleComponent>(target)) return;
        args.Handled = true;
        _popup.PopupEntity("Для компенсации шаттла используйте /shuttle_restore в Discord.", args.User, args.User);
    }
}
