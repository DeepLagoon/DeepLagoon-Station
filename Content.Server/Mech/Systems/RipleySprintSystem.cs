using Content.Shared.Actions;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Systems;

public sealed class RipleySprintSystem : EntitySystem
{
    private static readonly EntProtoId SprintAction = "ActionRipleySprint";
    private const float ChargeInterval = 0.5f;

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private MechSystem _mechs = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<RipleySprintComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<RipleySprintComponent, EntRemovedFromContainerMessage>(OnPilotOrBatteryRemoved);
        SubscribeLocalEvent<RipleySprintComponent, RipleySprintToggleEvent>(OnToggle);
    }

    private void OnPilotInserted(EntityUid uid, RipleySprintComponent sprint, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref sprint.ToggleAction, SprintAction, uid);
        _actions.SetToggled(sprint.ToggleAction, sprint.Active);
    }

    private void OnPilotOrBatteryRemoved(EntityUid uid, RipleySprintComponent sprint, EntRemovedFromContainerMessage args)
    {
        if (TryComp<MechComponent>(uid, out var mech) && (args.Container == mech.PilotSlot || args.Container == mech.BatterySlot))
            SetSprint(uid, sprint, false);
    }

    private void OnToggle(EntityUid uid, RipleySprintComponent sprint, RipleySprintToggleEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer ||
            !TryComp<MechPilotComponent>(args.Performer, out var pilot) || pilot.Mech != uid)
            return;

        args.Handled = true;
        if (sprint.Active)
        {
            SetSprint(uid, sprint, false);
            return;
        }

        // Pay for the first interval up front, so rapid toggling cannot give a free boost.
        if (!HasPower(mech) || !_mechs.TryChangeEnergy(uid, -(sprint.EnergyPerSecond * ChargeInterval), mech))
        {
            _popup.PopupEntity(Loc.GetString("ripley-sprint-no-power"), uid, args.Performer);
            return;
        }

        SetSprint(uid, sprint, true);
    }

    private bool HasPower(MechComponent mech) => !mech.Broken &&
        mech.BatterySlot.ContainedEntity != null && mech.Energy > 0 && !mech.IsPowerDisabled(_timing.CurTime);

    private void SetSprint(EntityUid uid, RipleySprintComponent sprint, bool active)
    {
        if (sprint.Active == active)
            return;

        sprint.Active = active;
        sprint.PaidTimeRemaining = active ? ChargeInterval : 0f;
        Dirty(uid, sprint);
        _actions.SetToggled(sprint.ToggleAction, active);
        _movement.RefreshMovementSpeedModifiers(uid);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<RipleySprintComponent, MechComponent>();
        while (query.MoveNext(out var uid, out var sprint, out var mech))
        {
            if (!sprint.Active)
                continue;

            if (mech.PilotSlot.ContainedEntity is not { } pilot || !HasPower(mech))
            {
                SetSprint(uid, sprint, false);
                continue;
            }

            sprint.PaidTimeRemaining -= frameTime;
            if (sprint.PaidTimeRemaining > 0f)
                continue;

            var intervals = 1f + MathF.Floor(-sprint.PaidTimeRemaining / ChargeInterval);
            var paidTime = ChargeInterval * intervals;
            if (!_mechs.TryChangeEnergy(uid, -(sprint.EnergyPerSecond * paidTime), mech))
            {
                SetSprint(uid, sprint, false);
                _popup.PopupEntity(Loc.GetString("ripley-sprint-no-power"), uid, pilot);
                continue;
            }

            sprint.PaidTimeRemaining += paidTime;
        }
    }
}
