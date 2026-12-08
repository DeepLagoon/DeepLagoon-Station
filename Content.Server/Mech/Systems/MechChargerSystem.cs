using Content.Server.Construction;
using Content.Server.Mech.Components;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Power;
using Content.Shared.Power.Components;

namespace Content.Server.Mech.Systems;

public sealed partial class MechChargerSystem : EntitySystem
{
    private const float Interval = 0.5f;

    [Dependency] private BatterySystem _battery = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private readonly HashSet<Entity<MechComponent>> _nearby = new();
    private readonly HashSet<EntityUid> _charged = new();
    private readonly List<ChargingTarget> _targets = new();
    private float _elapsed;

    private readonly record struct ChargingTarget(EntityUid Mech, EntityUid Cell, BatteryComponent Battery, float Missing);

    public override void Initialize()
    {
        SubscribeLocalEvent<MechChargerComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<MechChargerComponent, RefreshPartsEvent>(OnPartsRefreshed);
        SubscribeLocalEvent<MechChargerComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MechChargerComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<MechChargerComponent, PowerChangedEvent>(OnPowerChanged);
    }

    private static float ChargeRate(MechChargerComponent charger) =>
        charger.BaseChargeRate + charger.ChargeRatePerTier * (charger.CapacitorTier - 1f);

    private void OnPartsRefreshed(EntityUid uid, MechChargerComponent charger, RefreshPartsEvent args)
    {
        var tiers = 0;
        var count = 0;
        foreach (var state in args.Parts)
        {
            if (state.Part.PartType.Id != "Capacitor")
                continue;

            // DeepLagoon's four stock capacitors have machine-part ratings 1, 3, 4 and 6.
            var tier = state.Part.Rating switch
            {
                <= 1 => 1,
                <= 3 => 2,
                <= 4 => 3,
                _ => 4,
            };
            var quantity = state.Quantity();
            tiers += tier * quantity;
            count += quantity;
        }

        charger.CapacitorTier = count > 0 ? (float)tiers / count : 1f;
    }

    private void OnStartup(EntityUid uid, MechChargerComponent charger, ComponentStartup args)
    {
        if (TryComp<ApcPowerReceiverComponent>(uid, out var power))
            SetInactive(uid, charger, power);
    }

    private void OnAnchorChanged(EntityUid uid, MechChargerComponent charger, ref AnchorStateChangedEvent args)
    {
        if (TryComp<ApcPowerReceiverComponent>(uid, out var power))
            SetInactive(uid, charger, power);
    }

    private void OnPowerChanged(EntityUid uid, MechChargerComponent charger, ref PowerChangedEvent args)
    {
        if (TryComp<ApcPowerReceiverComponent>(uid, out var power) && !CanOperate(uid, charger, power))
            SetInactive(uid, charger, power);
    }

    private void OnExamined(EntityUid uid, MechChargerComponent charger, ExaminedEvent args)
    {
        var status = charger.State switch
        {
            MechChargerState.Idle => "mech-charger-state-idle",
            MechChargerState.Charging => "mech-charger-state-charging",
            MechChargerState.Unpowered => "mech-charger-state-unpowered",
            _ => "mech-charger-state-off",
        };
        args.PushMarkup(Loc.GetString("mech-charger-examine",
            ("status", Loc.GetString(status)), ("range", charger.Range),
            ("count", charger.ChargingCount), ("rate", MathF.Round(ChargeRate(charger), 1)),
            ("tier", MathF.Round(charger.CapacitorTier, 1))));
    }

    public override void Update(float frameTime)
    {
        _elapsed += frameTime;
        if (_elapsed < Interval)
            return;

        _elapsed %= Interval;
        _charged.Clear();
        var query = EntityQueryEnumerator<MechChargerComponent, ApcPowerReceiverComponent>();
        while (query.MoveNext(out var uid, out var charger, out var power))
        {
            if (CanOperate(uid, charger, power))
                ChargeNearby(uid, charger, power);
            else
                SetInactive(uid, charger, power);
        }
        _charged.Clear();
    }

    private bool CanOperate(EntityUid uid, MechChargerComponent charger, ApcPowerReceiverComponent power) =>
        Transform(uid).Anchored && !power.PowerDisabled && charger.BaseChargeRate > 0f &&
        (!power.NeedsPower || power.PowerReceived >= charger.IdlePower);

    private void SetInactive(EntityUid uid, MechChargerComponent charger, ApcPowerReceiverComponent power)
    {
        charger.ChargingCount = 0;
        var off = power.PowerDisabled || !Transform(uid).Anchored;
        power.Load = off ? 0f : charger.IdlePower;
        SetState(uid, charger, off ? MechChargerState.Off :
            CanOperate(uid, charger, power) ? MechChargerState.Idle : MechChargerState.Unpowered);
    }

    private void ChargeNearby(EntityUid uid, MechChargerComponent charger, ApcPowerReceiverComponent power)
    {
        var origin = _transform.GetMapCoordinates(uid);
        _lookup.GetEntitiesInRange(origin, charger.Range, _nearby, LookupFlags.Dynamic | LookupFlags.Sundries);
        var demand = 0f;
        foreach (var (mech, component) in _nearby)
        {
            if (component.Broken || _charged.Contains(mech) ||
                component.BatterySlot.ContainedEntity is not { } cell ||
                !TryComp<BatteryComponent>(cell, out var battery) ||
                battery.CurrentCharge >= battery.MaxCharge || !_battery.CanRecharge(cell))
                continue;

            var target = _transform.GetMapCoordinates(mech);
            if (!_interaction.InRangeUnobstructed(origin, target, charger.Range, predicate: hit => hit == uid || hit == mech))
                continue;

            var missing = battery.MaxCharge - battery.CurrentCharge;
            _targets.Add(new(mech, cell, battery, missing));
            demand += missing;
        }
        _nearby.Clear();

        var rate = ChargeRate(charger);
        var budget = rate * Interval;
        var activePower = Math.Max(1f, charger.BaseActivePower * (rate / charger.BaseChargeRate) - charger.IdlePower);
        var received = power.NeedsPower ? Math.Clamp((power.PowerReceived - charger.IdlePower) / activePower, 0f, 1f) : 1f;
        power.Load = charger.IdlePower + activePower * Math.Min(demand / budget, 1f);

        var remaining = budget * received;
        charger.ChargingCount = 0;
        // Fill the smallest deficits first so a nearly full mech does not waste its share.
        _targets.Sort(static (a, b) => a.Missing.CompareTo(b.Missing));
        for (var i = 0; i < _targets.Count && remaining > 0f; i++)
        {
            var target = _targets[i];
            var amount = Math.Min(target.Missing, remaining / (_targets.Count - i));
            if (!_battery.TrySetCharge(target.Cell, target.Battery.CurrentCharge + amount, target.Battery))
                continue;

            _charged.Add(target.Mech);
            remaining -= amount;
            charger.ChargingCount++;
        }
        _targets.Clear();

        SetState(uid, charger, charger.ChargingCount > 0 ? MechChargerState.Charging : MechChargerState.Idle);
    }

    private void SetState(EntityUid uid, MechChargerComponent charger, MechChargerState state)
    {
        if (charger.State == state)
            return;

        charger.State = state;
        _appearance.SetData(uid, MechChargerVisuals.State, state);
    }
}
