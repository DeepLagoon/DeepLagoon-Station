using Content.Shared.Actions;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Gravity;
using Content.Shared.Interaction;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Popups;
using Content.Shared.RCD;
using Content.Shared.RCD.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Systems;

public sealed class MechEngineeringToolsSystem : EntitySystem
{
    private static readonly EntProtoId ConfigureRcd = "ActionMechEngineeringConfigureRcd";
    private static readonly EntProtoId VacuumGrip = "ActionRipleyMKIIVacuumGrip";
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private SharedChargesSystem _charges = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedMechEngineeringToolsSystem _tools = default!;
    [Dependency] private MechSystem _mechs = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<MechEngineeringControlComponent, MechEngineeringConfigureRcdEvent>(OnConfigure);
        SubscribeLocalEvent<MechEngineeringControlComponent, MechEngineeringToggleVacuumGripEvent>(OnVacuumGrip);
        SubscribeLocalEvent<MechEngineeringControlComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<MechEngineeringControlComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<MechEngineeringControlComponent, EntRemovedFromContainerMessage>(OnPilotRemoved);
        SubscribeLocalEvent<MechEngineeringPoweredToolComponent, MechEquipmentRemovedEvent>(OnToolRemoved);
    }

    private void OnActivate(EntityUid uid, MechEngineeringControlComponent comp, ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex || args.User == uid || HasComp<MechPilotComponent>(args.User) ||
            !TryComp<MechComponent>(uid, out var mech) || !_mechs.CanInsert(uid, args.User, mech) ||
            !TryComp<DoAfterComponent>(args.User, out var doAfter))
            return;

        // E starts the same validated cockpit entry as the regular mech verbs, not storage.
        var entry = new DoAfterArgs(EntityManager, args.User, mech.EntryDelay, new MechEntryEvent(), uid, target: uid)
        {
            BreakOnMove = true,
            MultiplyDelay = false,
        };
        args.Handled = _doAfter.TryStartDoAfter(entry, doAfter);
    }

    private void OnPilotInserted(EntityUid uid, MechEngineeringControlComponent comp, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref comp.ConfigureRcdAction, ConfigureRcd, uid);
        if (HasComp<ItemToggleComponent>(uid))
        {
            _actions.AddAction(args.Entity, ref comp.VacuumGripAction, VacuumGrip, uid);
            _actions.SetToggled(comp.VacuumGripAction, _toggle.IsActivated(uid));
        }
    }

    private void OnPilotRemoved(EntityUid uid, MechEngineeringControlComponent comp, EntRemovedFromContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        if (HasComp<ItemToggleComponent>(uid) && _toggle.IsActivated(uid) &&
            _toggle.TryDeactivate(uid, predicted: false))
        {
            _actions.SetToggled(comp.VacuumGripAction, false);
            _gravity.RefreshWeightless(uid);
        }

        foreach (var tool in mech.EquipmentContainer.ContainedEntities)
        {
            if (HasComp<RCDComponent>(tool))
                _ui.CloseUi(tool, RcdUiKey.Key, args.Entity);
        }
    }

    private void OnVacuumGrip(EntityUid uid, MechEngineeringControlComponent comp, MechEngineeringToggleVacuumGripEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer ||
            !TryComp<MechPilotComponent>(args.Performer, out var pilot) || pilot.Mech != uid)
            return;

        args.Handled = true;
        if (!_toggle.Toggle(uid, args.Performer, predicted: false))
            return;

        _actions.SetToggled(comp.VacuumGripAction, _toggle.IsActivated(uid));
        _gravity.RefreshWeightless(uid);
    }

    private void OnToolRemoved(EntityUid uid, MechEngineeringPoweredToolComponent comp, ref MechEquipmentRemovedEvent args)
    {
        if (HasComp<RCDComponent>(uid))
            _ui.CloseUi(uid, RcdUiKey.Key);
    }

    private void OnConfigure(EntityUid uid, MechEngineeringControlComponent comp, MechEngineeringConfigureRcdEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.PilotSlot.ContainedEntity != args.Performer)
            return;

        args.Handled = true;
        if (!_tools.TryGetSelected(uid, out var tool) || !HasComp<RCDComponent>(tool))
        {
            _popup.PopupEntity(Loc.GetString("mech-engineering-select-rcd"), uid, args.Performer);
            return;
        }

        _ui.TryOpenUi(tool, RcdUiKey.Key, args.Performer);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MechEngineeringPoweredToolComponent, MechEquipmentComponent>();
        while (query.MoveNext(out var tool, out var power, out var eq))
        {
            if (now < power.NextScan || eq.EquipmentOwner is not { } chassis)
                continue;

            power.NextScan = now + TimeSpan.FromSeconds(1);
            if (!HasComp<MechEngineeringControlComponent>(chassis) || !TryComp<MechComponent>(chassis, out var mech) ||
                !mech.EquipmentContainer.Contains(tool) || mech.Broken)
                continue;

            if (_charges.GetMissingCharges(tool) <= 0)
            {
                power.NextRecharge = TimeSpan.Zero;
                continue;
            }

            var refill = new MechEngineeringRefillEvent(tool);
            RaiseLocalEvent(chassis, ref refill);
            if (refill.Refilled || _charges.GetMissingCharges(tool) <= 0)
            {
                power.NextRecharge = now + TimeSpan.FromSeconds(power.RechargeInterval);
                continue;
            }

            if (mech.BatterySlot.ContainedEntity == null || mech.IsPowerDisabled(now))
                continue;

            if (power.NextRecharge == TimeSpan.Zero)
            {
                power.NextRecharge = now + TimeSpan.FromSeconds(power.RechargeInterval);
                continue;
            }

            if (now < power.NextRecharge)
                continue;

            power.NextRecharge = now + TimeSpan.FromSeconds(power.RechargeInterval);
            if (_mechs.TryChangeEnergy(chassis, -power.RechargeEnergy, mech))
                _charges.AddCharges(tool, 1);
        }
    }
}
