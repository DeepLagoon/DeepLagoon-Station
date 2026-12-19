using System.Numerics;
using Content.Server.Mech.Systems;
using Content.Server.Power.EntitySystems;
using Content.Shared._DeepLagoon.Mech;
using Content.Shared.ActionBlocker;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.Interaction;
using Content.Shared.Mech.Components;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Mech;

public sealed class DurandBastionSystem : EntitySystem
{
    private static readonly EntProtoId ToggleAction = "ActionDurandBastion";
    private static readonly EntProtoId BarrierPrototype = "DurandBastionBarrier";
    private const float ChargeInterval = 0.5f;
    private const float MaxDeploySpeedSquared = 0.35f * 0.35f;
    private const float MaxDisplacementSquared = 0.15f * 0.15f;

    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private BatterySystem _battery = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private MechSystem _mechs = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DurandBastionComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<DurandBastionComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<DurandBastionComponent, EntRemovedFromContainerMessage>(OnPilotOrBatteryRemoved);
        SubscribeLocalEvent<DurandBastionComponent, DurandBastionToggleEvent>(OnToggle);
        SubscribeLocalEvent<DurandBastionComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DurandBastionBarrierComponent, DamageChangedEvent>(OnBarrierDamaged);
    }

    private void OnStartup(EntityUid uid, DurandBastionComponent bastion, ComponentStartup args)
    {
        if (bastion.PreAnchorBodyType is not { } original)
            return;

        ReleaseAnchor(uid, Transform(uid), original);
        bastion.PreAnchorBodyType = null;
        _mechs.SyncInstalledBattery(uid);
        _blocker.UpdateCanMove(uid);
    }

    private void OnPilotInserted(EntityUid uid, DurandBastionComponent bastion, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref bastion.ToggleAction, ToggleAction, uid);
        _actions.SetToggled(bastion.ToggleAction, false);
    }

    private void OnPilotOrBatteryRemoved(EntityUid uid, DurandBastionComponent bastion, EntRemovedFromContainerMessage args)
    {
        if (TryComp<MechComponent>(uid, out var mech) && (args.Container == mech.PilotSlot || args.Container == mech.BatterySlot))
            Retract(uid, bastion);
    }

    private void OnShutdown(EntityUid uid, DurandBastionComponent bastion, ComponentShutdown args)
    {
        Retract(uid, bastion);
    }

    private void OnToggle(EntityUid uid, DurandBastionComponent bastion, DurandBastionToggleEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer ||
            !TryComp<MechPilotComponent>(args.Performer, out var pilot) || pilot.Mech != uid)
            return;

        args.Handled = true;
        if (bastion.Active)
        {
            Retract(uid, bastion);
            return;
        }

        if (!TryComp<PhysicsComponent>(uid, out var body) || body.LinearVelocity.LengthSquared() > MaxDeploySpeedSquared ||
            MathF.Abs(body.AngularVelocity) > 0.35f)
        {
            _popup.PopupEntity(Loc.GetString("durand-bastion-must-stop"), uid, args.Performer);
            return;
        }

        var xform = Transform(uid);
        if (xform.Anchored || xform.GridUid is not { } gridUid ||
            !TryComp<MapGridComponent>(gridUid, out var grid) ||
            !_map.TryGetTileRef(gridUid, grid, xform.Coordinates, out var tile) || tile.Tile.IsEmpty)
        {
            _popup.PopupEntity(Loc.GetString("durand-bastion-needs-floor"), uid, args.Performer);
            return;
        }

        if (!HasPower(mech))
        {
            _popup.PopupEntity(Loc.GetString("durand-bastion-no-power"), uid, args.Performer);
            return;
        }

        var originalCoordinates = xform.Coordinates;
        var originalFacing = _transform.GetWorldRotation(xform);
        var originalVelocity = body.LinearVelocity;
        var originalAngularVelocity = body.AngularVelocity;
        var originalBodyType = body.BodyType;
        if (!_transform.AnchorEntity(uid, xform, gridUid, grid, tile.GridIndices))
        {
            // Native anchoring can move the chassis to the center before it fails to register the anchor.
            _transform.SetCoordinates(uid, originalCoordinates);
            _transform.SetWorldRotation(uid, originalFacing);
            _popup.PopupEntity(Loc.GetString("durand-bastion-needs-floor"), uid, args.Performer);
            return;
        }

        _transform.SetWorldRotation(uid, originalFacing);

        // Use the snapped tile center and unchanged heading for both the line check and the barrier.
        var shieldPosition = new EntityCoordinates(xform.ParentUid, xform.LocalPosition);
        var shieldFacing = xform.LocalRotation + Math.PI;
        if (!CanProject(uid, shieldPosition, shieldFacing))
        {
            RollbackAnchor();
            _popup.PopupEntity(Loc.GetString("durand-bastion-obstructed"), uid, args.Performer);
            return;
        }

        if (!_mechs.TryChangeEnergy(uid, -(bastion.DeployEnergy + bastion.EnergyPerSecond * ChargeInterval), mech))
        {
            RollbackAnchor();
            _popup.PopupEntity(Loc.GetString("durand-bastion-no-power"), uid, args.Performer);
            return;
        }

        var barrier = SpawnAttachedTo(BarrierPrototype, shieldPosition);
        _transform.SetLocalRotation(barrier, shieldFacing);
        Comp<DurandBastionBarrierComponent>(barrier).Chassis = uid;
        bastion.Barrier = barrier;
        bastion.Integrity = DurandBastionComponent.MaxIntegrity;
        bastion.CollapsePending = false;
        bastion.PreAnchorBodyType = originalBodyType;
        bastion.DeployedParent = xform.ParentUid;
        bastion.DeployedPosition = xform.LocalPosition;
        bastion.LastFacing = xform.LocalRotation;
        bastion.PaidTimeRemaining = ChargeInterval;
        bastion.Active = true;
        Dirty(uid, bastion);
        _actions.SetToggled(bastion.ToggleAction, true);
        _blocker.UpdateCanMove(uid);

        void RollbackAnchor()
        {
            ReleaseAnchor(uid, xform, originalBodyType);
            _transform.SetCoordinates(uid, originalCoordinates);
            _transform.SetWorldRotation(uid, originalFacing);
            _physics.SetLinearVelocity(uid, originalVelocity, body: body);
            _physics.SetAngularVelocity(uid, originalAngularVelocity, body: body);
        }
    }

    private void ReleaseAnchor(EntityUid uid, TransformComponent xform, BodyType originalBodyType)
    {
        // Native unanchoring normally sets Dynamic; mechs normally use KinematicController.
        if (xform.Anchored)
            _transform.Unanchor(uid, xform, setPhysics: false);

        _physics.TrySetBodyType(uid, originalBodyType, xform: xform);
    }

    private bool CanProject(EntityUid mech, EntityCoordinates origin, Angle shieldFacing)
    {
        const float outer = DurandBastionBarrierComponent.Radius + DurandBastionBarrierComponent.Thickness / 2f;
        const float halfAngle = DurandBastionBarrierComponent.HalfAngle;
        const int segments = DurandBastionBarrierComponent.Segments;
        for (var i = 0; i <= segments; i++)
        {
            var angle = -halfAngle + 2f * halfAngle * i / segments;
            var point = shieldFacing.RotateVec(DurandBastionBarrierComponent.LocalPoint(angle, outer));
            if (!_interaction.InRangeUnobstructed(mech, origin.Offset(point), range: 3f,
                    collisionMask: CollisionGroup.Impassable))
                return false;
        }

        return true;
    }

    private bool HasFloor(TransformComponent xform) =>
        xform.GridUid is { } gridUid && TryComp<MapGridComponent>(gridUid, out var grid) &&
        _map.TryGetTileRef(gridUid, grid, xform.Coordinates, out var tile) && !tile.Tile.IsEmpty;

    private void OnBarrierDamaged(EntityUid uid, DurandBastionBarrierComponent barrier, DamageChangedEvent args)
    {
        if (barrier.Chassis is not { } chassis || !TryComp<DurandBastionComponent>(chassis, out var bastion) ||
            !bastion.Active || bastion.CollapsePending || bastion.Barrier != uid ||
            !TryComp<MechComponent>(chassis, out var mech))
            return;

        var before = bastion.Integrity;
        var remaining = Math.Clamp(DurandBastionComponent.MaxIntegrity - args.Damageable.TotalDamage.Float(),
            0f, DurandBastionComponent.MaxIntegrity);
        if (before == remaining)
            return;

        bastion.Integrity = remaining;
        Dirty(chassis, bastion);

        // Use post-resistance damage and cap the bill at the integrity actually lost.
        var cost = (before - remaining) * bastion.EnergyPerDamage;
        var powered = HasPower(mech);
        if (powered && cost > 0f && mech.BatterySlot.ContainedEntity is { } battery)
        {
            var spent = -_battery.UseCharge(battery, cost);
            powered = spent + 0.005f >= cost && HasPower(mech);
        }

        // A hit may arrive from a physics contact. Retract in Update, not inside that contact.
        if (powered && remaining > 0f)
            return;

        bastion.CollapsePending = true;
        if (mech.PilotSlot.ContainedEntity is { } pilot)
        {
            var message = powered ? "durand-bastion-broken" : "durand-bastion-no-power";
            _popup.PopupEntity(Loc.GetString(message), chassis, pilot);
        }
    }

    private bool HasPower(MechComponent mech) => !mech.Broken &&
        mech.BatterySlot.ContainedEntity != null && mech.Energy > 0 && !mech.IsPowerDisabled(_timing.CurTime);

    private void Retract(EntityUid uid, DurandBastionComponent bastion)
    {
        if (!bastion.Active)
            return;

        bastion.Active = false;
        bastion.CollapsePending = false;
        bastion.Integrity = 0f;
        if (bastion.Barrier is { } barrier && !TerminatingOrDeleted(barrier))
            Del(barrier);
        bastion.Barrier = null;

        if (!TerminatingOrDeleted(uid))
        {
            if (bastion.PreAnchorBodyType is { } original)
                ReleaseAnchor(uid, Transform(uid), original);
            bastion.PreAnchorBodyType = null;
            Dirty(uid, bastion);
            _actions.SetToggled(bastion.ToggleAction, false);
            _blocker.UpdateCanMove(uid);
        }
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<DurandBastionComponent, MechComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var bastion, out var mech, out var xform))
        {
            if (!bastion.Active)
                continue;

            if (bastion.CollapsePending || mech.PilotSlot.ContainedEntity is not { } pilot ||
                !HasPower(mech) || !HasFloor(xform) ||
                bastion.Barrier is not { } barrier || TerminatingOrDeleted(barrier) ||
                !xform.Anchored || bastion.DeployedParent != xform.ParentUid ||
                Vector2.DistanceSquared(xform.LocalPosition, bastion.DeployedPosition) > MaxDisplacementSquared)
            {
                Retract(uid, bastion);
                continue;
            }

            if (bastion.LastFacing != xform.LocalRotation)
            {
                bastion.LastFacing = xform.LocalRotation;
                var origin = new EntityCoordinates(xform.ParentUid, bastion.DeployedPosition);
                var facing = bastion.LastFacing + Math.PI;
                if (!CanProject(uid, origin, facing))
                {
                    Retract(uid, bastion);
                    continue;
                }
                _transform.SetLocalPositionRotation(barrier, origin.Position, facing);
            }

            bastion.PaidTimeRemaining -= frameTime;
            if (bastion.PaidTimeRemaining > 0f)
                continue;

            var paidTime = (1f + MathF.Floor(-bastion.PaidTimeRemaining / ChargeInterval)) * ChargeInterval;
            if (!_mechs.TryChangeEnergy(uid, -(bastion.EnergyPerSecond * paidTime), mech))
            {
                Retract(uid, bastion);
                _popup.PopupEntity(Loc.GetString("durand-bastion-no-power"), uid, pilot);
                continue;
            }

            bastion.PaidTimeRemaining += paidTime;
        }
    }
}
