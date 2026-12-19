using System.Numerics;
using Content.Shared.Actions;
using Content.Shared.CCVar;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Systems;

public sealed class GygaxDashSystem : EntitySystem
{
    private static readonly EntProtoId DashAction = "ActionGygaxDash";

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private MechSystem _mechs = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<GygaxDashComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<GygaxDashComponent, EntRemovedFromContainerMessage>(OnPilotRemoved);
        SubscribeLocalEvent<GygaxDashComponent, GygaxDashActionEvent>(OnDash);
        SubscribeLocalEvent<MechEquipmentComponent, AttemptShootEvent>(OnShotAttempt);
    }

    private void OnPilotInserted(EntityUid uid, GygaxDashComponent dash, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref dash.Action, DashAction, uid);
        if (_timing.CurTime < dash.ReadyAt)
            _actions.SetCooldown(dash.Action, _timing.CurTime, dash.ReadyAt);
    }

    private void OnPilotRemoved(EntityUid uid, GygaxDashComponent dash, EntRemovedFromContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        dash.LastDirection = Vector2.Zero;
        if (dash.DashMotionUntil <= _timing.CurTime)
            return;

        dash.DashMotionUntil = TimeSpan.Zero;
        Dirty(uid, dash);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<GygaxDashComponent, MechComponent, InputMoverComponent>();
        while (query.MoveNext(out _, out var dash, out var mech, out var mover))
        {
            var direction = GetInputDirection(mover.HeldMoveButtons);
            if (mech.PilotSlot.ContainedEntity == null || !mover.CanMove || direction == Vector2.Zero)
                continue;

            dash.LastDirection = direction;
            dash.LastDirectionAt = _timing.CurTime;
        }
    }

    private void OnDash(EntityUid uid, GygaxDashComponent dash, GygaxDashActionEvent args)
    {
        var now = _timing.CurTime;
        if (args.Handled || now < dash.ReadyAt ||
            !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer ||
            !TryComp<MechPilotComponent>(args.Performer, out var pilot) || pilot.Mech != uid ||
            !TryComp<InputMoverComponent>(uid, out var mover) || !mover.CanMove ||
            !TryComp<PhysicsComponent>(uid, out var body) || !body.CanCollide || body.Mass <= 0 ||
            Transform(uid).Anchored)
            return;

        if (_mechs.IsUnsupportedInSpace(Transform(uid)))
        {
            _popup.PopupEntity(Loc.GetString("gygax-dash-no-traction"), uid, args.Performer);
            return;
        }

        const MoveButtons movement = MoveButtons.Left | MoveButtons.Right | MoveButtons.Up | MoveButtons.Down;
        var direction = GetInputDirection(mover.HeldMoveButtons);
        // A released input may borrow the recent direction; opposed held keys are intentionally neutral.
        if ((mover.HeldMoveButtons & movement) == 0 && now - dash.LastDirectionAt <= dash.RecentInputWindow)
            direction = dash.LastDirection;

        if (direction == Vector2.Zero)
        {
            _popup.PopupEntity(Loc.GetString("gygax-dash-no-direction"), uid, args.Performer);
            return;
        }

        if (_config.GetCVar(CCVars.RelativeMovement))
            direction = _mover.GetParentGridAngle(mover).RotateVec(direction);

        var before = body.LinearVelocity;
        // Keep perpendicular drift but assign the requested dash velocity explicitly.
        var speedDelta = dash.DashSpeed - Vector2.Dot(before, direction);
        if (speedDelta <= 0f)
            return;

        if (mech.IsPowerDisabled(now) || mech.Energy < dash.EnergyCost || mech.BatterySlot.ContainedEntity == null)
        {
            _popup.PopupEntity(Loc.GetString("gygax-dash-no-power"), uid, args.Performer);
            return;
        }

        if (!_physics.SetLinearVelocity(uid, before + direction * speedDelta, body: body))
            return;

        if (!_mechs.TryChangeEnergy(uid, -dash.EnergyCost, mech))
        {
            _physics.SetLinearVelocity(uid, before, body: body);
            _popup.PopupEntity(Loc.GetString("gygax-dash-no-power"), uid, args.Performer);
            return;
        }

        dash.DashMotionUntil = now + dash.DashDuration;
        Dirty(uid, dash);
        dash.ReadyAt = now + (args.Action.Comp?.UseDelay ?? TimeSpan.FromSeconds(6));
        dash.FiringLockedUntil = now + dash.FiringLockTime;
        args.Handled = true;

        var visual = new GygaxDashStartedEvent();
        RaiseLocalEvent(uid, ref visual);
    }

    private void OnShotAttempt(EntityUid uid, MechEquipmentComponent equipment, ref AttemptShootEvent args)
    {
        if (equipment.EquipmentOwner is not { } owner ||
            !TryComp<GygaxDashComponent>(owner, out var dash) || _timing.CurTime >= dash.FiringLockedUntil ||
            !TryComp<MechComponent>(owner, out var mech) || !mech.EquipmentContainer.Contains(uid))
            return;

        args.Cancelled = true;
    }

    private static Vector2 GetInputDirection(MoveButtons buttons)
    {
        var x = ((buttons & MoveButtons.Right) != 0 ? 1 : 0) - ((buttons & MoveButtons.Left) != 0 ? 1 : 0);
        var y = ((buttons & MoveButtons.Up) != 0 ? 1 : 0) - ((buttons & MoveButtons.Down) != 0 ? 1 : 0);
        var direction = new Vector2(x, y);
        return direction == Vector2.Zero ? direction : Vector2.Normalize(direction);
    }
}
