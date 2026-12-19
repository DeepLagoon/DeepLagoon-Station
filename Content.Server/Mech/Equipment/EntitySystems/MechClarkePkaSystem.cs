using Content.Server.Mech.Systems;
using Content.Shared.Actions;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Popups;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Equipment.EntitySystems;

/// <summary>Grants the overdrive action to the pilot of an eligible Clarke.</summary>
[RegisterComponent]
public sealed partial class MechClarkePkaControlComponent : Component
{
    public EntityUid? Action;
    public EntityUid? ActiveGun;
}

/// <summary>Overdrive settings and retained heat for the exosuit kinetic accelerator.</summary>
[RegisterComponent]
public sealed partial class MechClarkePkaOverdriveComponent : Component
{
    [DataField] public float RapidFireRate = 4.8f;
    [DataField] public float EnergyMultiplier = 2.5f;
    [DataField] public float HeatCapacity = 10.5f;
    [DataField] public float HeatDissipation = 2f;
    [DataField] public TimeSpan Cooldown = TimeSpan.FromSeconds(3.5);

    public bool Rapid;
    public float Heat;
    public TimeSpan LastHeatUpdate;
    public TimeSpan CooldownUntil;

    public bool UsesChassisPower(TimeSpan now) => Rapid || now < CooldownUntil;
}

/// <summary>Raised at ammo issuance, after rate and ordinary fire checks.</summary>
[ByRefEvent]
public record struct ClarkePkaPaymentEvent(float BaseCost, int Shots, int? Paid = null);

public sealed class MechClarkePkaSystem : EntitySystem
{
    private static readonly EntProtoId ToggleAction = "ActionMechClarkePkaOverdrive";

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MechSystem _mech = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    private readonly HashSet<EntityUid> _cooling = new();
    private readonly List<EntityUid> _finished = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<MechClarkePkaControlComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<MechClarkePkaControlComponent, EntRemovedFromContainerMessage>(OnPilotRemoved);
        SubscribeLocalEvent<MechClarkePkaControlComponent, MechClarkePkaToggleEvent>(OnToggle);
        SubscribeLocalEvent<MechClarkePkaOverdriveComponent, MechEquipmentRemovedEvent>(OnEquipmentRemoved);
        SubscribeLocalEvent<MechClarkePkaOverdriveComponent, GunRefreshModifiersEvent>(OnRefresh);
        SubscribeLocalEvent<MechClarkePkaOverdriveComponent, ShotAttemptedEvent>(OnShotAttempt);
        SubscribeLocalEvent<MechClarkePkaOverdriveComponent, ClarkePkaPaymentEvent>(OnPayShots);
    }

    private void OnPilotInserted(EntityUid uid, MechClarkePkaControlComponent control, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech))
            return;

        if (args.Container == mech.EquipmentContainer)
        {
            if (TryComp<MechClarkePkaOverdriveComponent>(args.Entity, out var pka))
                PublishHeat(args.Entity, pka, _timing.CurTime);
            return;
        }

        if (args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref control.Action, ToggleAction, uid);
        _actions.SetToggled(control.Action, false);
        foreach (var equipment in mech.EquipmentContainer.ContainedEntities)
        {
            if (!HasComp<MechClarkePkaHeatComponent>(equipment) &&
                TryComp<MechClarkePkaOverdriveComponent>(equipment, out var pka))
                PublishHeat(equipment, pka, _timing.CurTime);
        }
    }

    private void OnPilotRemoved(EntityUid uid, MechClarkePkaControlComponent control, EntRemovedFromContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech))
            return;

        if (args.Container == mech.PilotSlot)
            StopRapid(control);
        else if (args.Container == mech.EquipmentContainer && HasComp<MechClarkePkaOverdriveComponent>(args.Entity))
        {
            if (control.ActiveGun == args.Entity)
                StopRapid(control, refresh: false);
            RemComp<MechClarkePkaHeatComponent>(args.Entity);
            _gun.RefreshModifiers(args.Entity);
        }
    }

    private void OnToggle(EntityUid uid, MechClarkePkaControlComponent control, MechClarkePkaToggleEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer)
            return;

        args.Handled = true;
        if (control.ActiveGun != null)
        {
            StopRapid(control);
            _popup.PopupEntity(Loc.GetString("mech-clarke-pka-normal"), uid, args.Performer);
            return;
        }

        if (mech.CurrentSelectedEquipment is not { } gun || !mech.EquipmentContainer.Contains(gun) ||
            !TryComp<MechClarkePkaOverdriveComponent>(gun, out var pka))
        {
            _popup.PopupEntity(Loc.GetString("mech-clarke-pka-select"), uid, args.Performer);
            return;
        }

        if (_timing.CurTime < pka.CooldownUntil)
        {
            _popup.PopupEntity(Loc.GetString("mech-clarke-pka-cooling"), uid, args.Performer);
            return;
        }

        if (mech.BatterySlot.ContainedEntity == null || mech.Energy <= 0 || mech.IsPowerDisabled(_timing.CurTime))
        {
            _popup.PopupEntity(Loc.GetString("mech-clarke-pka-no-power"), uid, args.Performer);
            return;
        }

        control.ActiveGun = gun;
        pka.Rapid = true;
        _actions.SetToggled(control.Action, true);
        _gun.RefreshModifiers(gun);
        _popup.PopupEntity(Loc.GetString("mech-clarke-pka-rapid"), uid, args.Performer);
    }

    private bool TryGetClarke(EntityUid gun, out EntityUid owner, out MechComponent mech)
    {
        if (TryComp<MechEquipmentComponent>(gun, out var equipment) && equipment.EquipmentOwner is { } uid &&
            HasComp<MechClarkePkaControlComponent>(uid) && TryComp<MechComponent>(uid, out var found) &&
            found.EquipmentContainer.Contains(gun))
        {
            owner = uid;
            mech = found;
            return true;
        }

        owner = default;
        mech = default!;
        return false;
    }

    private void OnEquipmentRemoved(EntityUid uid, MechClarkePkaOverdriveComponent pka, ref MechEquipmentRemovedEvent args)
    {
        if (TryComp<MechClarkePkaControlComponent>(args.Mech, out var control) && control.ActiveGun == uid)
            StopRapid(control);
    }

    private void StopRapid(MechClarkePkaControlComponent control, bool refresh = true)
    {
        var gun = control.ActiveGun;
        control.ActiveGun = null;
        _actions.SetToggled(control.Action, false);
        if (gun is not { } uid || !TryComp<MechClarkePkaOverdriveComponent>(uid, out var pka))
            return;
        pka.Rapid = false;
        if (refresh)
            _gun.RefreshModifiers(uid);
    }

    private void OnRefresh(Entity<MechClarkePkaOverdriveComponent> ent, ref GunRefreshModifiersEvent args)
    {
        if (!TryGetClarke(ent.Owner, out _, out _))
            return;
        if (ent.Comp.Rapid)
            args.FireRate = MathF.Max(args.FireRate, ent.Comp.RapidFireRate);
    }

    private void OnShotAttempt(Entity<MechClarkePkaOverdriveComponent> ent, ref ShotAttemptedEvent args)
    {
        if (!ent.Comp.UsesChassisPower(_timing.CurTime) || !TryGetClarke(ent.Owner, out var owner, out var mech))
            return;
        if (_timing.CurTime < ent.Comp.CooldownUntil || mech.Broken ||
            mech.PilotSlot.ContainedEntity is not { } pilot || (args.User != owner && args.User != pilot) ||
            mech.CurrentSelectedEquipment != ent.Owner)
            args.Cancel();
    }

    private void OnPayShots(Entity<MechClarkePkaOverdriveComponent> ent, ref ClarkePkaPaymentEvent args)
    {
        var now = _timing.CurTime;
        if (!ent.Comp.UsesChassisPower(now) || !TryGetClarke(ent.Owner, out var owner, out var mech))
            return;

        args.Paid = 0;
        if (!ent.Comp.Rapid || now < ent.Comp.CooldownUntil || mech.Broken ||
            mech.PilotSlot.ContainedEntity is not { } pilot || mech.CurrentSelectedEquipment != ent.Owner ||
            !TryComp<MechClarkePkaControlComponent>(owner, out var control) || control.ActiveGun != ent.Owner)
            return;

        var pka = ent.Comp;
        pka.Heat = MathF.Max(0f, pka.Heat - (float) (now - pka.LastHeatUpdate).TotalSeconds * pka.HeatDissipation);
        pka.LastHeatUpdate = now;
        var cost = args.BaseCost * pka.EnergyMultiplier * mech.WeaponEnergyUseMultiplier;
        var paid = 0;
        while (paid < args.Shots && _mech.TryChangeEnergy(owner, -cost, mech))
        {
            paid++;
            pka.Heat += 1f;
            if (pka.Heat < pka.HeatCapacity)
                continue;

            pka.CooldownUntil = now + pka.Cooldown;
            _cooling.Add(ent.Owner);
            StopRapid(control);
            _popup.PopupEntity(Loc.GetString("mech-clarke-pka-overheated"), owner, pilot);
            break;
        }

        args.Paid = paid;
        if (paid > 0)
            PublishHeat(ent.Owner, pka, now);
    }

    // Send a snapshot only on a shot or installation. The panel derives cooling between snapshots.
    private void PublishHeat(EntityUid uid, MechClarkePkaOverdriveComponent pka, TimeSpan now)
    {
        var heat = EnsureComp<MechClarkePkaHeatComponent>(uid);
        var capacity = MathF.Max(1f, pka.HeatCapacity);
        heat.SampleAt = now;
        heat.CoolingUntil = pka.CooldownUntil;
        heat.Dissipation = pka.HeatDissipation / capacity;
        heat.Fraction = now < pka.CooldownUntil
            ? Math.Clamp((float) ((pka.CooldownUntil - now).TotalSeconds / pka.Cooldown.TotalSeconds), 0f, 1f)
            :
                pka.CooldownUntil > pka.LastHeatUpdate ? 0f :
                Math.Clamp((pka.Heat - (float) (now - pka.LastHeatUpdate).TotalSeconds * pka.HeatDissipation) / capacity, 0f, 1f);
        Dirty(uid, heat);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        _finished.Clear();
        foreach (var uid in _cooling)
        {
            if (!TryComp<MechClarkePkaOverdriveComponent>(uid, out var pka) ||
                TerminatingOrDeleted(uid))
            {
                _finished.Add(uid);
                continue;
            }

            if (now < pka.CooldownUntil)
                continue;

            pka.Heat = 0f;
            pka.LastHeatUpdate = now;
            _finished.Add(uid);
        }

        foreach (var uid in _finished)
            _cooling.Remove(uid);
    }
}
