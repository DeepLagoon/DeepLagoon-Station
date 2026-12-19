using Content.Shared.Actions;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Systems;

namespace Content.Shared.Mech.EntitySystems;

public sealed class SharedRipleySprintSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<RipleySprintComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshMovement);
    }

    private void OnRefreshMovement(EntityUid uid, RipleySprintComponent sprint, RefreshMovementSpeedModifiersEvent args)
    {
        if (sprint.Active)
            args.ModifySpeed(sprint.MovementMultiplier);
    }
}

public sealed partial class RipleySprintToggleEvent : InstantActionEvent;
