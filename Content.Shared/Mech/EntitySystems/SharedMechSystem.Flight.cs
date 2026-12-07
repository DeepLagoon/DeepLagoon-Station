using Content.Shared.Actions;
using Content.Shared.Gravity;
using Content.Shared.Movement.Components;
using Robust.Shared.Physics.Events;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared.Mech.EntitySystems;

public abstract partial class SharedMechSystem
{
    [Dependency] private SharedGravitySystem _flightGravity = default!;
    [Dependency] private SharedMapSystem _flightMap = default!;

    private void InitializeFlight()
    {
        SubscribeLocalEvent<MechComponent, PreventCollideEvent>(OnMechPreventCollide);
        SubscribeLocalEvent<MechSpaceFlightComponent, MechToggleFlightEvent>(OnToggleFlight);
        SubscribeLocalEvent<MechSpaceFlightComponent, MechToggleFlightCameraEvent>(OnToggleFlightCamera);
    }

    private void OnMechPreventCollide(EntityUid uid, MechComponent mech, ref PreventCollideEvent args)
    {
        if (HasComp<MechComponent>(args.OtherEntity))
        {
            var ourFlight =
                TryComp<MechSpaceFlightComponent>(uid, out var flight)
                && flight.Active;

            var otherFlight =
                TryComp<MechSpaceFlightComponent>(
                    args.OtherEntity, out var other)
                && other.Active;

            if (!ourFlight && !otherFlight)
                args.Cancelled = true;

            return;
        }

        if (HasComp<MobMoverComponent>(args.OtherEntity))
            args.Cancelled = true;
    }

    private void OnToggleFlight(EntityUid uid, MechSpaceFlightComponent flight, MechToggleFlightEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer)
            return;

        args.Handled = true;
        if (flight.Active && IsUnsupportedInSpace(Transform(uid)))
            return;

        SetFlightMode(uid, flight, !flight.Active);
        UpdateMechZoom(args.Performer, mech, flight);
    }

    private void OnToggleFlightCamera(EntityUid uid, MechSpaceFlightComponent flight, MechToggleFlightCameraEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) ||
            mech.PilotSlot.ContainedEntity != args.Performer)
            return;

        args.Handled = true;
        flight.CameraUnlocked = !flight.CameraUnlocked;
        DirtyField(uid, flight, nameof(flight.CameraUnlocked));
        _actions.SetToggled(flight.CameraActionEntity, flight.LockCamera != flight.CameraUnlocked);
    }

    private void SetFlightMode(EntityUid uid, MechSpaceFlightComponent flight, bool active)
    {
        if (!active)
            flight.AutoActivated = false;
        if (flight.Active == active && flight.HeldButtons == ShuttleButtons.None)
            return;

        flight.Active = active;
        flight.HeldButtons = ShuttleButtons.None;
        _mover.ClearMechMovementInput(uid);
        Dirty(uid, flight);
        _actions.SetToggled(flight.ModeActionEntity, active);
    }

    public bool IsUnsupportedInSpace(TransformComponent transform)
    {
        if (transform.GridUid is { } grid && TryComp<MapGridComponent>(grid, out var gridComp) &&
            _flightMap.TryGetTileRef(grid, gridComp, transform.Coordinates, out var tile) && !tile.Tile.IsEmpty)
            return false;

        // Grid gravity alone supplies no footing over a missing tile.
        // A planetary map can still support ordinary movement off-grid.
        return transform.MapUid is { } map && !_flightGravity.EntityGridOrMapHaveGravity(map);
    }

    public bool UpdateFlightForSurface(EntityUid uid, MechComponent mech, MechSpaceFlightComponent flight, bool unsupported)
    {
        if (!_net.IsServer || mech.Broken || mech.PilotSlot.ContainedEntity is not { } pilot ||
            (unsupported ? flight.Active : !flight.AutoActivated))
            return false;

        flight.AutoActivated = unsupported;
        SetFlightMode(uid, flight, unsupported);
        UpdateMechZoom(pilot, mech, flight);
        return true;
    }

    public void UseFlightEnergy(EntityUid uid, MechComponent mech, MechSpaceFlightComponent flight, float frameTime)
    {
        if (!_net.IsServer)
            return;

        flight.PendingEnergyUse += flight.EnergyPerSecond * frameTime * 0.1f;
        if (flight.PendingEnergyUse < MathF.Min(5f, mech.Energy.Float()))
            return;

        var charge = (int) flight.PendingEnergyUse;
        if (mech.Energy < 1)
        {
            flight.PendingEnergyUse = 0;
            TryChangeEnergy(uid, -mech.Energy, mech);
            return;
        }

        flight.PendingEnergyUse -= charge;
        TryChangeEnergy(uid, -Content.Shared.FixedPoint.FixedPoint2.Min(mech.Energy, charge), mech);
    }
}

public sealed partial class MechToggleFlightEvent : InstantActionEvent;
public sealed partial class MechToggleFlightCameraEvent : InstantActionEvent;
