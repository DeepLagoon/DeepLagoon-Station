using Content.Shared.Mech.Components;
using Content.Shared.Movement.Pulling.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameStates;

namespace Content.Shared.Movement.Pulling.Systems;

[RegisterComponent, NetworkedComponent]
public sealed partial class MechTowingComponent : Component;

public sealed partial class PullingSystem
{
    public bool TryGetControlledPuller(EntityUid user, out EntityUid puller)
    {
        puller = user;
        if (!TryComp<MechPilotComponent>(user, out var pilot) || !HasComp<MechTowingComponent>(pilot.Mech))
            return true;

        if (TerminatingOrDeleted(pilot.Mech) || !TryComp<MechComponent>(pilot.Mech, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != user || !HasComp<PullerComponent>(pilot.Mech))
            return false;

        puller = pilot.Mech;
        return true;
    }

    private void OnTowPilotExited(EntityUid uid, MechTowingComponent towing, EntRemovedFromContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot ||
            !TryComp<PullerComponent>(uid, out var puller) || puller.Pulling is not { } target ||
            !TryComp<PullableComponent>(target, out var pullable) || pullable.Puller != uid)
            return;

        StopPulling(target, pullable);
    }
}
