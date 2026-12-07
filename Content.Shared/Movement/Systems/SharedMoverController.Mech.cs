using System.Numerics;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Movement.Components;
using Robust.Shared.Physics.Components;

namespace Content.Shared.Movement.Systems;

public abstract partial class SharedMoverController
{
    [Dependency] private SharedMechSystem _mech = default!;

    public void ClearMechMovementInput(EntityUid uid)
    {
        if (MoverQuery.TryComp(uid, out var mover))
            SetMoveInput((uid, mover), MoveButtons.None);
    }

    protected bool TryHandleMechFlightInput(EntityUid pilot, ShuttleButtons button, bool pressed)
    {
        if (!TryComp<MechPilotComponent>(pilot, out var rider) ||
            !TryComp<MechSpaceFlightComponent>(rider.Mech, out var flight) ||
            !flight.Active || !TryComp<MechComponent>(rider.Mech, out var mech) ||
            mech.PilotSlot.ContainedEntity != pilot)
            return false;

        const ShuttleButtons flightButtons = ShuttleButtons.StrafeUp | ShuttleButtons.StrafeDown |
            ShuttleButtons.StrafeLeft | ShuttleButtons.StrafeRight | ShuttleButtons.RotateLeft |
            ShuttleButtons.RotateRight | ShuttleButtons.Brake;
        button &= flightButtons;
        var next = pressed ? flight.HeldButtons | button : flight.HeldButtons & ~button;
        if (next != flight.HeldButtons)
        {
            flight.HeldButtons = next;
            DirtyField(rider.Mech, flight, nameof(flight.HeldButtons));
        }

        return true;
    }

    private bool HandleMechFlight(EntityUid uid, MechComponent mech, PhysicsComponent body,
        TransformComponent xform, float frameTime)
    {
        var unsupported = _mech.IsUnsupportedInSpace(xform);
        if (!TryComp<MechSpaceFlightComponent>(uid, out var flight))
        {
            // Off-grid, the normal mover allows pushing off actual colliders.
            // A grid parent alone does not supply footing over a missing tile.
            return unsupported && xform.GridUid != null || mech.IsPowerDisabled(Timing.CurTime);
        }

        if (_mech.UpdateFlightForSurface(uid, mech, flight, unsupported) || mech.IsPowerDisabled(Timing.CurTime))
            return true;

        if (!flight.Active)
        {
            if (unsupported)
                return true;

            if (MechHasDrivePower(mech))
                ApplyMechAngularDrive(uid, body, 0f, 80f * frameTime);

            return false;
        }

        if (!MechHasDrivePower(mech))
            return true;

        var buttons = flight.HeldButtons;
        var braking = (buttons & ShuttleButtons.Brake) != 0;
        var power = mech.MaxEnergy > 0 && mech.Energy <= mech.MaxEnergy * 0.05f
            ? mech.CriticalPowerStateSpeedPenalty
            : 1f;
        var velocity = body.LinearVelocity; // Map axes, relative to the transform parent.
        var delta = Vector2.Zero;
        if (braking)
        {
            var speed = velocity.Length();
            if (speed > 0f)
                delta = -velocity * MathF.Min(1f, flight.BrakeAcceleration * power * frameTime / speed);
        }
        else
        {
            var forward = ButtonAxis(buttons, ShuttleButtons.StrafeUp, ShuttleButtons.StrafeDown);
            var strafe = ButtonAxis(buttons, ShuttleButtons.StrafeRight, ShuttleButtons.StrafeLeft);
            var thrust = new Vector2(-strafe * flight.StrafeAcceleration,
                -forward * (forward >= 0 ? flight.ForwardAcceleration : flight.ReverseAcceleration));
            if (forward != 0 && strafe != 0)
                thrust *= 0.70710678f;

            delta = _transform.GetWorldRotation(xform).RotateVec(thrust) * (power * frameTime);
            var speedLimit = flight.MaxSpeed * power;
            var next = velocity + delta;
            // Project the requested acceleration onto the speed envelope. An external
            // impulse already above the limit can coast or be opposed with bounded thrust.
            var allowed = MathF.Max(speedLimit, velocity.Length());
            if (next.LengthSquared() > allowed * allowed)
                delta = next * (allowed / next.Length()) - velocity;
        }

        var turn = braking ? 0 : ButtonAxis(buttons, ShuttleButtons.RotateLeft, ShuttleButtons.RotateRight);
        var angularAcceleration = turn == 0
            ? MathF.Max(flight.AngularBrakeAcceleration, 80f)
            : flight.AngularAcceleration;

        var angularDrive = ApplyMechAngularDrive(
            uid,
            body,
            turn * flight.MaxAngularSpeed * power,
            angularAcceleration * power * frameTime);
        if (delta != Vector2.Zero)
            PhysicsSystem.ApplyLinearImpulse(uid, delta * body.Mass, body: body);

        if (delta != Vector2.Zero || angularDrive)
            _mech.UseFlightEnergy(uid, mech, flight, frameTime);

        return true;
    }

    private static bool MechHasDrivePower(MechComponent mech) =>
        !mech.Broken && mech.PilotSlot.ContainedEntity != null && mech.Energy > 0 &&
        mech.BatterySlot.ContainedEntity != null;

    private bool ApplyMechAngularDrive(EntityUid uid, PhysicsComponent body, float target, float maxDelta)
    {
        var delta = Math.Clamp(target - body.AngularVelocity, -maxDelta, maxDelta);
        if (delta == 0f || body.InvI <= 0f)
            return false;

        PhysicsSystem.ApplyAngularImpulse(uid, delta / body.InvI, body: body);
        return true;
    }

    private static int ButtonAxis(ShuttleButtons buttons, ShuttleButtons positive, ShuttleButtons negative) =>
        ((buttons & positive) != 0 ? 1 : 0) - ((buttons & negative) != 0 ? 1 : 0);
}
