using Content.Server.Power.Components;
using Content.Shared._Crescent.ShipShields;
using Content.Server._DeepLagoon.ShipShields.Components;

namespace Content.Server._DeepLagoon.ShipShields;

public sealed partial class ShipShieldGridPowerSystem : EntitySystem
{
    private const float UpdateInterval = 0.5f;

    private readonly List<(EntityUid Uid, ShipShieldGridPowerComponent Grid, ShipShieldEmitterComponent Emitter)> _due = new();
    private readonly Dictionary<EntityUid, float> _surplus = new();
    private readonly Dictionary<EntityUid, float> _installed = new();
    private readonly Dictionary<EntityUid, float> _drawn = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ShipShieldGridPowerComponent, ComponentShutdown>(OnShutdown);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _due.Clear();

        var query = EntityQueryEnumerator<ShipShieldGridPowerComponent, ShipShieldEmitterComponent>();
        while (query.MoveNext(out var uid, out var grid, out var emitter))
        {
            grid.Accumulator += frameTime;

            if (grid.Accumulator < UpdateInterval)
                continue;

            grid.Accumulator -= UpdateInterval;
            _due.Add((uid, grid, emitter));
        }

        if (_due.Count == 0)
            return;

        MeasureGrids();

        foreach (var (uid, grid, emitter) in _due)
        {
            var gridUid = Transform(uid).GridUid;
            grid.Surplus = gridUid is { } key ? _surplus.GetValueOrDefault(key) : 0f;

            var target = CalculateBonus(grid, grid.Surplus);

            grid.Bonus = MathHelper.Lerp(grid.Bonus, target, Math.Clamp(grid.Smoothing, 0f, 1f));

            var multiplier = 1f + grid.Bonus;

            if (MathHelper.CloseToPercent(emitter.MaxDrawMultiplier, multiplier))
                continue;

            emitter.MaxDrawMultiplier = multiplier;
            emitter.DamageLimitMultiplier = multiplier;
        }
    }

    private void OnShutdown(Entity<ShipShieldGridPowerComponent> ent, ref ComponentShutdown args)
    {
        if (!TryComp<ShipShieldEmitterComponent>(ent, out var emitter))
            return;

        emitter.MaxDrawMultiplier = 1f;
        emitter.DamageLimitMultiplier = 1f;
    }

    private void MeasureGrids()
    {
        _surplus.Clear();
        _installed.Clear();
        _drawn.Clear();

        var suppliers = EntityQueryEnumerator<PowerSupplierComponent, TransformComponent>();
        while (suppliers.MoveNext(out _, out var supplier, out var xform))
        {
            if (xform.GridUid is { } grid)
                _installed[grid] = _installed.GetValueOrDefault(grid) + supplier.MaxSupply;
        }

        var receivers = EntityQueryEnumerator<ApcPowerReceiverComponent, TransformComponent>();
        while (receivers.MoveNext(out _, out var receiver, out var xform))
        {
            if (xform.GridUid is { } grid)
                _drawn[grid] = _drawn.GetValueOrDefault(grid) + receiver.Load;
        }

        var consumers = EntityQueryEnumerator<PowerConsumerComponent, TransformComponent>();
        while (consumers.MoveNext(out _, out var consumer, out var xform))
        {
            if (xform.GridUid is { } grid)
                _drawn[grid] = _drawn.GetValueOrDefault(grid) + consumer.DrawRate;
        }

        foreach (var (grid, installed) in _installed)
        {
            _surplus[grid] = MathF.Max(0f, installed - _drawn.GetValueOrDefault(grid));
        }
    }

    private static float CalculateBonus(ShipShieldGridPowerComponent grid, float surplus)
    {
        if (grid.ReferenceSurplus <= 0f || grid.MaxBonus <= 0f)
            return 0f;

        return grid.MaxBonus * Math.Clamp(surplus / grid.ReferenceSurplus, 0f, 1f);
    }
}
