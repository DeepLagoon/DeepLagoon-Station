using System.Linq;
using Content.Server._NF.Bank;
using Content.Server.Radio.EntitySystems;
using Content.Server.Wires;
using Content.Shared.Damage;
using Content.Shared.Doors.Components;
using Content.Shared.Emag.Systems;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Radio;
using Content.Shared.Tools.Systems;
using Content.Shared.Wires;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.GuardTurret;

public sealed partial class GuardTurretSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private RadioSystem _radio = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static readonly ProtoId<RadioChannelPrototype> LocalChannel = "Traffic";

    public override void Initialize()
    {
        SubscribeLocalEvent<PackedGuardTurretComponent, InteractUsingEvent>(OnUnpack);
        SubscribeLocalEvent<GuardTurretComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<GuardTurretComponent, AnchorStateChangedEvent>(OnAnchor);
        SubscribeLocalEvent<DoorComponent, WireActionStartedEvent>(OnWire);
        // SharedDoorSystem owns the DoorComponent subscription for this event.
        SubscribeLocalEvent<MetaDataComponent, GotEmaggedEvent>(OnEmag);
        SubscribeLocalEvent<GuardTurretComponent, DamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<MobStateChangedEvent>(OnMobState);
        InitializeGun();
    }

    private void OnUnpack(Entity<PackedGuardTurretComponent> pack, ref InteractUsingEvent args)
    {
        if (args.Handled || TerminatingOrDeleted(pack) || !_tools.HasQuality(args.Used, "Pulsing"))
            return;

        args.Handled = true;
        var xform = Transform(pack);
        if (xform.GridUid is not { } grid || xform.ParentUid != grid ||
            !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            !_interaction.InRangeUnobstructed(args.User, pack.Owner))
        {
            _popup.PopupEntity(Loc.GetString("dl-guard-turret-floor"), pack, args.User);
            return;
        }

        var tile = _map.CoordinatesToTile(grid, mapGrid, xform.Coordinates);
        if (_map.GetTileRef(grid, mapGrid, tile).Tile.IsEmpty ||
            _map.GetAnchoredEntities(grid, mapGrid, tile).Any(BlocksPlacement))
        {
            _popup.PopupEntity(Loc.GetString("dl-guard-turret-floor"), pack, args.User);
            return;
        }

        var turret = SpawnAttachedTo(pack.Comp.Turret, _map.GridTileToLocal(grid, mapGrid, tile));
        var guard = Comp<GuardTurretComponent>(turret);
        guard.Installer = args.User;
        if (TryComp<BankCharacterComponent>(args.User, out var character))
        {
            guard.OwnerUser = character.User;
            guard.OwnerProfile = character.Profile;
        }

        QueueDel(pack);
        _popup.PopupEntity(Loc.GetString("dl-guard-turret-installed"), turret, args.User);
    }

    private bool BlocksPlacement(EntityUid uid) =>
        HasComp<DoorComponent>(uid) || HasComp<GuardTurretComponent>(uid) ||
        TryComp<PhysicsComponent>(uid, out var physics) && physics.CanCollide &&
        TryComp<FixturesComponent>(uid, out var fixtures) && fixtures.Fixtures.Values.Any(f => f.Hard);

    private bool IsOwner(GuardTurretComponent guard, EntityUid target) =>
        guard.Installer == target ||
        guard.OwnerUser != Guid.Empty && guard.OwnerProfile > 0 &&
        TryComp<BankCharacterComponent>(target, out var character) &&
        character.User == guard.OwnerUser && character.Profile == guard.OwnerProfile;

    private void OnMapInit(Entity<GuardTurretComponent> ent, ref MapInitEvent args) => RegisterDoors(ent);

    private void OnAnchor(Entity<GuardTurretComponent> ent, ref AnchorStateChangedEvent args)
    {
        ent.Comp.Targets.Clear();
        RegisterDoors(ent);
    }

    private bool IsEntrance(EntityUid door) =>
        HasComp<AirlockComponent>(door) ||
        MetaData(door).EntityPrototype is { } proto &&
        _prototypes.EnumerateAllParents<EntityPrototype>(proto.ID).Any(p => p.id == "BaseShutter");

    private bool InRange(Entity<GuardTurretComponent> ent, EntityUid other) =>
        Transform(ent).Coordinates.TryDistance(EntityManager, Transform(other).Coordinates, out var distance) &&
        distance <= ent.Comp.Range;

    private void RegisterDoors(Entity<GuardTurretComponent> ent)
    {
        ent.Comp.Doors.Clear();
        var xform = Transform(ent);
        SetCharger(ent);
        if (!xform.Anchored)
            return;

        foreach (var (uid, _) in _lookup.GetEntitiesInRange<DoorComponent>(xform.Coordinates, ent.Comp.Range))
        {
            if (IsEntrance(uid) && InRange(ent, uid))
                ent.Comp.Doors.Add(uid);
        }
    }

    private void OnWire(Entity<DoorComponent> door, ref WireActionStartedEvent args)
    {
        if (args.Action is WiresAction.Cut or WiresAction.Pulse)
            Alarm(door, args.User);
    }

    private void OnEmag(Entity<MetaDataComponent> door, ref GotEmaggedEvent args)
    {
        // An attempted override is an incident even when the lock resists it.
        if (HasComp<DoorComponent>(door) && (args.Type & (EmagType.Access | EmagType.Interaction)) != 0)
            Alarm(door, args.UserUid);
    }

    private void Alarm(EntityUid door, EntityUid user)
    {
        var query = EntityQueryEnumerator<GuardTurretComponent>();
        while (query.MoveNext(out var uid, out var guard))
        {
            if (!Transform(uid).Anchored || !InRange((uid, guard), door))
                continue;

            // A door may be placed later, or loaded after its turret during map initialization.
            if (!guard.Doors.Contains(door))
            {
                if (!IsEntrance(door))
                    continue;

                guard.Doors.Add(door);
            }

            Respond((uid, guard), user, false);
        }
    }

    private void OnDamage(Entity<GuardTurretComponent> ent, ref DamageChangedEvent args)
    {
        if (args.DamageIncreased && args.Origin is { } attacker && Transform(ent).Anchored)
            Respond(ent, attacker, true);
    }

    private bool ValidTarget(Entity<GuardTurretComponent> ent, EntityUid target) =>
        target != ent.Owner && _mobs.IsAlive(target) && !IsOwner(ent.Comp, target) &&
        !_containers.IsEntityInContainer(target) && InRange(ent, target);

    private void Respond(Entity<GuardTurretComponent> ent, EntityUid target, bool attacked)
    {
        if (!ValidTarget(ent, target))
            return;

        var response = !attacked ? GuardResponse.Intrusion :
            HasAp(ent) ? GuardResponse.DefensiveAp : GuardResponse.DefensiveStun;
        if (ent.Comp.Targets.TryGetValue(target, out var current) && current >= response)
            return;

        SetResponse(ent, target, response);
    }

    private void SetResponse(Entity<GuardTurretComponent> ent, EntityUid target, GuardResponse response)
    {
        ent.Comp.Targets[target] = response;
        var message = response switch
        {
            GuardResponse.Intrusion => "dl-guard-turret-intrusion",
            GuardResponse.DefensiveAp => "dl-guard-turret-lethal",
            _ => "dl-guard-turret-fallback",
        };
        _radio.SendRadioMessage(ent, Loc.GetString(message, ("target", Name(target))), LocalChannel, ent);
    }

    private void OnMobState(MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Critical && args.Origin is { } uid &&
            TryComp<GuardTurretComponent>(uid, out var guard) && guard.Targets.Remove(args.Target))
            _radio.SendRadioMessage(uid, Loc.GetString("dl-guard-turret-critical"), LocalChannel, uid);
    }
}
