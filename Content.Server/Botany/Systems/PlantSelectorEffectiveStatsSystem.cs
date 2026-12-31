using System;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.GameTicking;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

public readonly record struct PlantSelectorEffectiveStats(int Yield, float Potency,
    float Maturation, float Production, bool AppliedSelectorState,
    float? Lifespan = null, HarvestType? HarvestMode = null,
    float? WaterConsumption = null, float? NutrientConsumption = null, float? ToxinsTolerance = null,
    float? RecoveryMultiplier = null, float? TemperatureRangeBonusK = null, bool SleepWithoutWater = false);

/// <summary>Server-only read model. Does not mutate genes, state, or snapshots.</summary>
public sealed partial class PlantSelectorEffectiveStatsSystem : EntitySystem
{
    [Dependency] private PlantSelectorMapSystem _map = default!;
    [Dependency] private BotanySystem _botany = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorStateComponent, PlantOperationalStatsQueryEvent>(OnOperationalStats);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            // Clear derived network cache immediately; round/species gates still validate every read.
            var projections = AllEntityQuery<PlantSelectorGrowthProjectionComponent>();
            while (projections.MoveNext(out var uid, out var projection))
            {
                if (!projection.Active)
                    continue;
                projection.Active = false;
                Dirty(uid, projection);
            }
        });
    }

    private void OnOperationalStats(Entity<PlantSelectorStateComponent> ent, ref PlantOperationalStatsQueryEvent args)
    {
        if (TryGetStats(ent.Owner, args.Prototype, out var stats))
            ApplyQueryResult(ref args, stats);
    }

    public static void ApplyQueryResult(ref PlantOperationalStatsQueryEvent query, PlantSelectorEffectiveStats stats)
    {
        if (stats.AppliedSelectorState)
        {
            var native = query.Stats;
            query.Stats = native with
            {
                Yield=stats.Yield, Potency=stats.Potency, Maturation=stats.Maturation, Production=stats.Production,
                AppliedSelectorState=true, Lifespan=stats.Lifespan ?? native.Lifespan,
                HarvestMode=native.HarvestMode is null ? null : stats.HarvestMode ?? native.HarvestMode,
                WaterConsumption=native.WaterConsumption is null ? null : stats.WaterConsumption ?? native.WaterConsumption,
                NutrientConsumption=native.NutrientConsumption is null ? null : stats.NutrientConsumption ?? native.NutrientConsumption,
                ToxinsTolerance=native.ToxinsTolerance is null ? null : stats.ToxinsTolerance ?? native.ToxinsTolerance,
                RecoveryMultiplier=native.RecoveryMultiplier is null ? null : stats.RecoveryMultiplier ?? native.RecoveryMultiplier,
                TemperatureRangeBonusK=native.TemperatureRangeBonusK is null ? null : stats.TemperatureRangeBonusK ?? native.TemperatureRangeBonusK,
                SleepWithoutWater=native.WaterConsumption is not null && stats.SleepWithoutWater
            };
        }
    }

    public bool TryGetStats(EntityUid source, EntProtoId prototype, out PlantSelectorEffectiveStats stats)
    {
        stats = default;
        if (!TryComp<PlantComponent>(source, out var plant))
            return false;
        TryComp<PlantGrowthComponent>(source, out var growth);
        TryComp<PlantToxinsComponent>(source, out var toxins);
        TryComp<PlantHarvestComponent>(source, out var harvest);
        TryComp<PlantAtmosphericComponent>(source, out var atmosphere);
        var native = PlantOperationalStats.Native(plant, growth, toxins, harvest, atmosphere);
        stats = new(native.Yield, native.Potency, native.Maturation, native.Production, false,
            native.Lifespan, native.HarvestMode, native.WaterConsumption,
            native.NutrientConsumption, native.ToxinsTolerance, native.RecoveryMultiplier, native.TemperatureRangeBonusK);

        // Ordinary plants take the cheap native path without even generating a round map.
        if (!TryComp<PlantSelectorStateComponent>(source, out var state)
            || state.OwnedNodes.Count <= 1 || state.SpeciesId != prototype.Id
            || MetaData(source).EntityPrototype is { } actual && actual.ID != prototype.Id
            || !_map.TryGetMap(prototype.Id, out var map)
            || state.RoundSeed != map.RoundSeed
            || !GameGenomeAdapter.TryRead(_botany, EntityManager, source, prototype, out var baseline)
            || baseline is null)
            return true;

        // Both actual ordinary characteristics and learned node IDs are copied for this read.
        var derived = Resolve(baseline, state, map);
        if (derived.AppliedSelectorState)
            stats = derived with
            {
                Lifespan=derived.Lifespan ?? stats.Lifespan,
                HarvestMode=stats.HarvestMode is null ? null : derived.HarvestMode ?? stats.HarvestMode,
                WaterConsumption=stats.WaterConsumption is null ? null : derived.WaterConsumption ?? stats.WaterConsumption,
                NutrientConsumption=stats.NutrientConsumption is null ? null : derived.NutrientConsumption ?? stats.NutrientConsumption,
                ToxinsTolerance=stats.ToxinsTolerance is null ? null : derived.ToxinsTolerance ?? stats.ToxinsTolerance,
                RecoveryMultiplier=stats.RecoveryMultiplier is null ? null : derived.RecoveryMultiplier ?? stats.RecoveryMultiplier,
                TemperatureRangeBonusK=stats.TemperatureRangeBonusK is null ? null : derived.TemperatureRangeBonusK ?? stats.TemperatureRangeBonusK,
                SleepWithoutWater=stats.WaterConsumption is not null && derived.SleepWithoutWater
            };
        return true;
    }

    public int GetNewBatchAmount(EntityUid source, EntProtoId prototype, int vanillaAmount, int yieldMod)
    {
        return TryGetStats(source, prototype, out var stats)
            ? NewBatchAmount(vanillaAmount, yieldMod, stats) : vanillaAmount;
    }

    public static PlantSelectorEffectiveStats Resolve(GameGenomeBaseline baseline,
        PlantSelectorStateComponent? state, GenomeMap? map)
    {
        var native = baseline.Stats;
        var ordinary = new PlantSelectorEffectiveStats((int)native.Yield, (float)native.Potency,
            (float)native.Maturation, (float)native.Production, false,
            (float)native.Lifespan, native.HarvestMode, (float?)native.WaterConsumption,
            (float?)native.NutrientConsumption, (float?)native.ToxinsTolerance,
            (float?)native.RecoveryMultiplier, native.TemperatureRangeK is not null ? 0f : null);
        if (map is null || state is null || state.RoundSeed != map.RoundSeed
            || state.SpeciesId != map.SpeciesId || baseline.SpeciesId != map.SpeciesId
            || state.OwnedNodes.Count <= 1 || !state.OwnedNodes.Contains("root"))
            return ordinary;

        // Fail closed on invalid saved state, including a transition node that should have
        // been consumed by the purchase/species-change path. Do not repair state on read.
        var byId = map.NodesById;
        foreach (var id in state.OwnedNodes)
            if (!byId.TryGetValue(id, out var node) || node.Kind == NodeKind.Transition ||
                (node.Kind != NodeKind.Root && (node.PropertyId is null ||
                 !EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect) || effect.Kind != node.Kind)))
                return ordinary;

        var learned = LearnedGenome.ForMap(map, state.OwnedNodes, state.HarvestSingleOverride, state.HarvestModeOverride);
        var forecast = GameGenomeAdapter.Forecast(baseline, map, learned);
        var projected = forecast.Projected;
        if (forecast.IgnoredStaleSelection || projected.Yield > int.MaxValue)
            return ordinary;
        // A live native growth capability and a validated learned node are both
        // required. The flag is transient, never a new transferred/saved gene.
        var sleep = native.WaterConsumption.HasValue && state.OwnedNodes.Any(id =>
            byId[id].Kind == NodeKind.Unique && byId[id].PropertyId is { } propertyId && EffectCatalog.ById.TryGetValue(propertyId, out var effect) &&
            SelectorEnvironmentRules.IsSleepEffect(effect));
        return new((int)projected.Yield, (float)projected.Potency,
            (float)projected.Maturation, (float)projected.Production, true,
            (float)projected.Lifespan, projected.HarvestMode, (float?)projected.WaterConsumption,
            (float?)projected.NutrientConsumption, (float?)projected.ToxinsTolerance,
            (float?)projected.RecoveryMultiplier, (float?)(projected.TemperatureRangeK - native.TemperatureRangeK), sleep);
    }

    public static int NewBatchAmount(int vanillaAmount, int yieldMod, PlantSelectorEffectiveStats stats)
    {
        if (!stats.AppliedSelectorState)
            return vanillaAmount;
        if (stats.Yield <= 0)
            return 0;
        // Exact vanilla YieldMod rule for valid values, with a non-wrapping overflow fallback.
        var amount = (long)stats.Yield * (yieldMod < 0 ? 1 : yieldMod);
        return amount > int.MaxValue ? vanillaAmount : (int)Math.Max(1L, amount);
    }
}
