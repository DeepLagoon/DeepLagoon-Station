using Content.Server.Mech.Components;
using Content.Shared.Emp;
using Content.Shared.FixedPoint;
using Content.Shared.Mech.Components;
using Content.Shared.Power.Components;
using Robust.Shared.Containers;

namespace Content.Server.Mech.Systems;

public sealed partial class MechSystem
{
    private bool TryGetBatteryMech(EntityUid cell, out Entity<MechComponent> mech)
    {
        if (_container.TryGetContainingContainer((cell, null, null), out var container) &&
            TryComp<MechComponent>(container.Owner, out var component) &&
            component.BatterySlot == container)
        {
            mech = (container.Owner, component);
            return true;
        }

        mech = default;
        return false;
    }

    internal void SyncInstalledBattery(EntityUid uid)
    {
        // Restoring a populated slot does not raise an insertion event. Component startup
        // may also run before SharedMechSystem has cached the slot on the chassis.
        if (TryComp<MechComponent>(uid, out var mech) &&
            _container.TryGetContainer(uid, mech.BatterySlotId, out var slot) &&
            slot is ContainerSlot { ContainedEntity: { } cell } && TryComp<BatteryComponent>(cell, out var battery))
            SyncBattery((uid, mech), cell, battery);
    }

    private void SyncBattery(Entity<MechComponent> mech, EntityUid cell, BatteryComponent battery)
    {
        var energy = (FixedPoint2)battery.CurrentCharge;
        var max = (FixedPoint2)battery.MaxCharge;
        var critical = max <= 0 || energy <= max * 0.05f;
        var disabledUntil = TryComp<MechFuelCellComponent>(cell, out var fuel) ? fuel.DisabledUntil : TimeSpan.Zero;
        var comp = mech.Comp;
        if (comp.Energy == energy && comp.MaxEnergy == max &&
            comp.CriticalPowerState == critical && comp.PowerDisabledUntil == disabledUntil)
            return;

        var criticalChanged = critical != comp.CriticalPowerState;
        comp.Energy = energy;
        comp.MaxEnergy = max;
        comp.CriticalPowerState = critical;
        comp.PowerDisabledUntil = disabledUntil;
        Dirty(mech);

        if (criticalChanged)
            _movementSpeed.RefreshMovementSpeedModifiers(mech);
    }

    private void OnMechFuelCellPulse(EntityUid uid, MechComponent mech, ref EmpPulseEvent args)
    {
        if (mech.BatterySlot.ContainedEntity is { } cell &&
            TryComp<MechFuelCellComponent>(cell, out var fuel))
            ApplyFuelCellPulse(cell, fuel, ref args);
    }

    private void OnFuelCellPulse(EntityUid cell, MechFuelCellComponent fuel, ref EmpPulseEvent args)
    {
        ApplyFuelCellPulse(cell, fuel, ref args);
    }

    private void ApplyFuelCellPulse(EntityUid cell, MechFuelCellComponent fuel, ref EmpPulseEvent args)
    {
        if (!TryComp<BatteryComponent>(cell, out var battery) ||
            args.Context?.TryHandle(cell) == false)
            return;

        var now = _mechTiming.CurTime;
        fuel.EmpHits = now >= fuel.ResetHitsAt ? 1 : Math.Min(fuel.EmpHits + 1, 4);
        fuel.ResetHitsAt = now + TimeSpan.FromSeconds(60);

        string? notification = null;
        if (fuel.EmpHits == 3)
        {
            var until = now + TimeSpan.FromSeconds(40);
            if (until > fuel.DisabledUntil)
                fuel.DisabledUntil = until;
            notification = "mech-fuel-cell-emp-offline";
        }
        else if (fuel.EmpHits >= 4)
        {
            var until = now + TimeSpan.FromSeconds(60);
            if (until > fuel.DisabledUntil)
                fuel.DisabledUntil = until;
            if (until > fuel.RechargeBlockedUntil)
                fuel.RechargeBlockedUntil = until;
            notification = "mech-fuel-cell-emp-lockout";
        }

        args.Affected = true;
        _battery.SetCharge(cell, fuel.EmpHits >= 4 ? 0 : battery.CurrentCharge - battery.MaxCharge * 0.2f, battery);
        if (!TryGetBatteryMech(cell, out var mech))
            return;

        // The lock can change even if the cell was already empty.
        SyncBattery(mech, cell, battery);
        if (notification != null && mech.Comp.PilotSlot.ContainedEntity is { } pilot)
            _popup.PopupEntity(Loc.GetString(notification), mech, pilot);
    }
}
