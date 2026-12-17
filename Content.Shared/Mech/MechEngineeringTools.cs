using System.Diagnostics.CodeAnalysis;
using Content.Shared._DeepLagoon.Mech;
using Content.Shared.Actions;
using Content.Shared.Interaction;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Popups;
using Content.Shared.RCD.Components;
using Robust.Shared.GameStates;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared.Mech;

[RegisterComponent, NetworkedComponent]
public sealed partial class MechEngineeringControlComponent : Component
{
    public EntityUid? ConfigureRcdAction;
    public EntityUid? VacuumGripAction;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class MechEngineeringPoweredToolComponent : Component
{
    [DataField] public float EnergyPerCharge = 24f;
    [DataField] public float RechargeInterval = 12f;
    [DataField] public float RechargeEnergy = 10f;
    public TimeSpan NextScan;
    public TimeSpan NextRecharge;
}

public sealed partial class MechEngineeringConfigureRcdEvent : InstantActionEvent;

public sealed partial class MechEngineeringToggleVacuumGripEvent : InstantActionEvent;

[ByRefEvent]
public record struct MechEngineeringRefillEvent(EntityUid Tool, bool Refilled = false);

public sealed class SharedMechEngineeringToolsSystem : EntitySystem
{
    [Dependency] private SharedMechSystem _mechs = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<MechEngineeringControlComponent, GetUsedEntityEvent>(OnGetUsedEntity);
    }

    private void OnGetUsedEntity(EntityUid uid, MechEngineeringControlComponent component, ref GetUsedEntityEvent args)
    {
        if (!args.Handled && TryGetSelected(uid, out var tool) &&
            (HasComp<MechEngineeringPoweredToolComponent>(tool) || HasComp<RipleyEngineeringClampComponent>(tool)))
            args.Used = tool;
    }

    public bool TryGetSelected(EntityUid mech, out EntityUid tool)
    {
        tool = default;
        if (!HasComp<MechEngineeringControlComponent>(mech) || !TryComp<MechComponent>(mech, out var comp) ||
            comp.Broken || comp.PilotSlot.ContainedEntity == null || comp.CurrentSelectedEquipment is not { } selected ||
            !comp.EquipmentContainer.Contains(selected) || TerminatingOrDeleted(selected))
            return false;

        tool = selected;
        return true;
    }

    public bool TryGetPreviewChassis(EntityUid pilot, out EntityUid chassis)
    {
        chassis = default;
        if (!TryComp<MechPilotComponent>(pilot, out var rider) ||
            !HasComp<MechEngineeringControlComponent>(rider.Mech) ||
            !TryComp<MechComponent>(rider.Mech, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != pilot)
            return false;

        chassis = rider.Mech;
        return true;
    }

    public bool TryGetMountedPreviewTool<T>(EntityUid pilot, out EntityUid chassis, out EntityUid tool,
        [NotNullWhen(true)] out T? component) where T : Component
    {
        tool = default;
        component = null;
        return TryGetPreviewChassis(pilot, out chassis) && TryGetSelected(chassis, out tool) &&
            HasComp<MechEngineeringPoweredToolComponent>(tool) && TryComp(tool, out component);
    }

    public bool TryGetRcdForSwipe(EntityUid chassis, out EntityUid tool)
    {
        tool = default;
        if (!HasComp<MechEngineeringControlComponent>(chassis) ||
            !TryComp<MechComponent>(chassis, out var mech) || mech.Broken)
            return false;

        if (mech.CurrentSelectedEquipment is { } selected && mech.EquipmentContainer.Contains(selected) &&
            HasComp<RCDComponent>(selected) && !TerminatingOrDeleted(selected))
        {
            tool = selected;
            return true;
        }

        // An unoccupied mech can still be authorized provided the swipe has only one destination.
        foreach (var item in mech.EquipmentContainer.ContainedEntities)
        {
            if (TerminatingOrDeleted(item) || !HasComp<RCDComponent>(item))
                continue;

            if (tool.IsValid())
                return false;

            tool = item;
        }

        return tool.IsValid();
    }

    public bool TryGetOperator(EntityUid tool, EntityUid user, out EntityUid chassis, out EntityUid pilot,
        [NotNullWhen(true)] out MechComponent? mech)
    {
        chassis = TryComp<MechPilotComponent>(user, out var rider) ? rider.Mech : user;
        pilot = default;
        mech = null;
        if (!TryGetSelected(chassis, out var selected) || selected != tool || !TryComp(chassis, out mech) ||
            mech.PilotSlot.ContainedEntity is not { } occupant || (user != chassis && user != occupant))
            return false;

        pilot = occupant;
        return true;
    }

    public bool TryUsePower(EntityUid tool, EntityUid user, int charges, NetEntity? expectedPilot,
        bool pay = false, bool showPopup = true)
    {
        if (!TryComp<MechEngineeringPoweredToolComponent>(tool, out var power))
            return true;

        if (!TryGetOperator(tool, user, out var chassis, out var pilot, out var mech) ||
            (expectedPilot != null && GetNetEntity(pilot) != expectedPilot))
            return false;

        var cost = power.EnergyPerCharge * Math.Max(1, charges);
        if (mech.BatterySlot.ContainedEntity != null && !mech.IsPowerDisabled(_timing.CurTime) && mech.Energy.Float() >= cost &&
            (!pay || (_net.IsServer && _mechs.TryChangeEnergy(chassis, -cost, mech))))
            return true;

        if (showPopup && _net.IsServer)
            _popup.PopupEntity(Loc.GetString("mech-engineering-no-power"), chassis, pilot);
        return false;
    }
}
