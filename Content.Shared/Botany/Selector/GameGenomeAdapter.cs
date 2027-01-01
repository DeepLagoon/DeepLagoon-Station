using System.Collections.Immutable;
using System.Collections.Generic;
using System;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Map;
namespace Content.Shared.Botany.Selector.Effects;

public sealed record RecipeEntry(string Id, PlantChemQuantity Quantity, bool Food);
public sealed record NativeReagentForecast(string Id, decimal Min, decimal Max, decimal PotencyDivisor,
    bool Inherent, bool Food, decimal Before, decimal AfterPotency);
public sealed record GamePlantStats(decimal Yield, decimal Potency, decimal Maturation, decimal Production, decimal Lifespan,
    decimal Endurance, decimal? WaterConsumption, decimal? NutrientConsumption, decimal? ToxinsTolerance,
    HarvestType? HarvestMode, bool ExistingSeedlessTrait, decimal? FreshnessMinutes = null, decimal? SeedsPerHarvest = null,
    decimal? RecoveryMultiplier = null, decimal? TemperatureRangeK = null);
public sealed record GameGenomeBaseline(string SpeciesId, string? NameLocId, GamePlantStats Stats,
    IReadOnlyList<RecipeEntry>? Recipe);
public sealed record GameGenomeForecast(GamePlantStats Before, GamePlantStats Projected,
    IReadOnlyList<NativeReagentForecast>? Reagents, decimal? ProjectedFoodTotal, decimal? ProjectedOtherTotal,
    IReadOnlyList<PendingGameplayEffect> PendingGameplayEffects, bool IgnoredStaleSelection,
    IReadOnlyList<AllocatedReagentAmount>? AllocatedReagents = null,
    bool ChemistryAllocationUnavailable = false);

public static class GameGenomeAdapter
{
    public static bool TryRead(BotanySystem botany, IEntityManager entities, EntityUid? snapshot,
        EntProtoId prototype, out GameGenomeBaseline? baseline)
    {
        baseline = null;
        // Never allow a broken live snapshot to silently masquerade as an unmodified prototype.
        if (snapshot is { } uid && !entities.TryGetComponent<PlantComponent>(uid, out _))
            return false;
        if (!botany.TryGetPlantComponent<PlantComponent>(snapshot, prototype, out var plant))
            return false;
        // A live plant's absent optional components are actually absent. The
        // fallback to native prototype fields is retained for partial owned seed snapshots.
        var live = snapshot is { } source && entities.TryGetComponent<PlantHolderComponent>(source, out _) &&
            entities.TryGetComponent<MetaDataComponent>(source, out var metadata) && metadata.EntityPrototype != null;
        var plantData = Read<PlantDataComponent>();
        decimal? freshness = plantData is { ProductPrototypes.Count: > 0 } &&
            plantData.ProductPrototypes.All(product => SelectorFreshnessRules.IsSupportedRawPrototype(botany, product))
            ? SelectorFreshnessRules.RawMinutes : null;
        baseline = Capture(prototype, plant, plantData, Read<PlantChemicalsComponent>(),
            Read<PlantGrowthComponent>(), Read<PlantToxinsComponent>(), Read<PlantHarvestComponent>(),
            Read<PlantTraitSeedlessComponent>() != null, Read<PlantAtmosphericComponent>(), freshness);
        return true;

        T? Read<T>() where T : class, IComponent, new()
        {
            if (live)
                return entities.TryGetComponent<T>(snapshot!.Value, out var actual) ? actual : null;
            return botany.TryGetPlantComponent<T>(snapshot, prototype, out var saved) ? saved : null;
        }
    }

    private static bool IsFood(string id) => id is "Nutriment" or "Vitamin" or "Protein";
    private static decimal Units(FixedPoint2 amount) => amount.Value / 100m;

    public static GameGenomeBaseline Capture(EntProtoId prototype, PlantComponent plant,
        PlantDataComponent? plantData, PlantChemicalsComponent? chemicals, PlantGrowthComponent? growth,
        PlantToxinsComponent? toxins, PlantHarvestComponent? harvest, bool seedless, PlantAtmosphericComponent? atmosphere = null, decimal? freshnessMinutes = null)
    {
        if (plant is null) throw new ArgumentException("Value cannot be null.", nameof(plant));
        // Keep only value copies, never the entity's mutable dictionary or component references.
        IReadOnlyList<RecipeEntry>? recipe = chemicals is null ? null : ImmutableArray.CreateRange(chemicals.Chemicals
            .OrderBy(kv => kv.Key.Id, StringComparer.Ordinal)
            .Select(kv => new RecipeEntry(kv.Key.Id, kv.Value, IsFood(kv.Key.Id))).ToArray());
        var stats = new GamePlantStats(plant.Yield, (decimal)plant.Potency, (decimal)plant.Maturation,
            (decimal)plant.Production, (decimal)plant.Lifespan, (decimal)plant.Endurance,
            growth is null ? null : (decimal)growth.WaterConsumption,
            growth is null ? null : (decimal)growth.NutrientConsumption,
            toxins is null ? null : (decimal)toxins.ToxinsTolerance, harvest?.HarvestRepeat, seedless,
            FreshnessMinutes: freshnessMinutes,
            RecoveryMultiplier: growth is not null ? 1m : null,
            TemperatureRangeK: atmosphere is null ? null :
                SelectorEnvironmentRules.ReadNativeTemperatureRange(atmosphere.LowHeatTolerance, atmosphere.HighHeatTolerance));
        return new(prototype.Id, plantData?.Name.Id, stats, recipe);
    }

    /// <summary>Forecast the current ready tray, or a proposed plan at that same toxin reading.
    /// Tolerance itself may change under the plan. The harvest path keeps using the frozen
    /// batch-level condition rather than recalculating from a newer reading.</summary>
    public static GameGenomeForecast ForecastObservedToxins(GameGenomeBaseline baseline, GenomeMap map,
        LearnedGenome learned, int? priorHarvests, float? toxinLevel)
    {
        var known = SelectorStressRules.IsModerate(toxinLevel, (float?)baseline.Stats.ToxinsTolerance).HasValue;
        var forecast = Forecast(baseline, map, learned, priorHarvests, known ? false : null);
        if (known && SelectorStressRules.IsModerate(toxinLevel, (float?)forecast.Projected.ToxinsTolerance) == true &&
            !forecast.IgnoredStaleSelection && learned.NodeIds.Any(id =>
                map.NodesById.TryGetValue(id, out var node) && node.PropertyId == "stress"))
            return Forecast(baseline, map, learned, priorHarvests, true);
        return forecast;
    }

    public static GameGenomeForecast Forecast(GameGenomeBaseline baseline, GenomeMap map,
        LearnedGenome learned, int? priorHarvests = null, bool? moderateToxins = null)
    {
        if (baseline is null) throw new ArgumentException("Value cannot be null.", nameof(baseline));
        if (priorHarvests < 0)
            throw new ArgumentOutOfRangeException(nameof(priorHarvests));
        var b = baseline.Stats;
        var missing = new HashSet<EffectTarget> { EffectTarget.SeedsPerHarvest };
        if (b.FreshnessMinutes is null) missing.Add(EffectTarget.FreshnessMinutes);
        if (b.WaterConsumption is null) missing.Add(EffectTarget.WaterPerCycle);
        if (b.NutrientConsumption is null) missing.Add(EffectTarget.FeedPerCycle);
        if (b.ToxinsTolerance is null) missing.Add(EffectTarget.ToxinTolerance);
        if (b.HarvestMode is null) missing.Add(EffectTarget.SingleHarvest);
        if (b.RecoveryMultiplier is null) missing.Add(EffectTarget.HealthRecoveryRate);
        if (b.TemperatureRangeK is null) missing.Add(EffectTarget.TemperatureToleranceSpanK);
        if (baseline.Recipe is null || baseline.Recipe.All(r => r.Food)) missing.Add(EffectTarget.ExistingOtherSubstances);
        if (baseline.Recipe is null || baseline.Recipe.All(r => !r.Food)) missing.Add(EffectTarget.ExistingFoodSubstances);
        if (baseline.Recipe is null || baseline.Recipe.Count == 0) missing.Add(EffectTarget.ExistingSubstances);
        // Placeholder zeroes are NEVER exposed as observations or applied as unsupported effects.
        // The native profile masks absent fields; the result retains null.
        var core = new GenomeBaseSample(baseline.SpeciesId, b.Yield, b.Potency, b.Maturation, b.Production, b.Lifespan,
            0m, 0m, b.WaterConsumption ?? 0m, b.NutrientConsumption ?? 0m, b.ToxinsTolerance ?? 0m,
            b.FreshnessMinutes ?? 0m, 0m, b.HarvestMode == HarvestType.NoRepeat, b.RecoveryMultiplier ?? 1m, b.TemperatureRangeK ?? 0m);
        var evaluation = GenomeEvaluator.Evaluate(core, map, learned, priorHarvests ?? 0,
            new NativeGenomeProfile(NativeTotals, missing, priorHarvests.HasValue, moderateToxins));
        var stats = evaluation.Stats;
        HarvestType? mode = b.HarvestMode is null ? null :
            stats.SingleHarvest ? HarvestType.NoRepeat :
            b.HarvestMode == HarvestType.SelfHarvest ? HarvestType.SelfHarvest : HarvestType.Repeat;
        if (b.HarvestMode is not null && !evaluation.IgnoredStaleSelection &&
            SelectorHarvestOrder.ResolveMode(map, learned.NodeIds, learned.HarvestModeOverride,
                learned.HarvestSingleOverride) is { } selectedMode)
        {
            // A native self-harvesting species keeps that ability under old Regeneration,
            // unless the new unique SelfHarvest was explicitly learned and later overridden.
            mode = selectedMode == HarvestType.Repeat && b.HarvestMode == HarvestType.SelfHarvest &&
                !SelectorHarvestOrder.HasSelfHarvest(map, learned.NodeIds) ? HarvestType.SelfHarvest : selectedMode;
        }
        var projected = b with { Yield=stats.Yield, Potency=stats.Potency, Maturation=stats.MaturationCycles,
            Production=stats.HarvestInterval, Lifespan=stats.Lifespan,
            WaterConsumption=b.WaterConsumption is null ? null : stats.WaterPerCycle,
            NutrientConsumption=b.NutrientConsumption is null ? null : stats.FeedPerCycle,
            ToxinsTolerance=b.ToxinsTolerance is null ? null : stats.ToxinTolerance, HarvestMode=mode,
            FreshnessMinutes=b.FreshnessMinutes is null ? null : stats.FreshnessMinutes,
            RecoveryMultiplier=b.RecoveryMultiplier is null ? null : stats.RecoveryMultiplier,
            TemperatureRangeK=b.TemperatureRangeK is null ? null : stats.TemperatureRangeK };
        // Native potency-only amounts are retained for analysis/recipe display.
        // Derived distribution is separate, never written back into the recipe.
        IReadOnlyList<NativeReagentForecast>? reagentForecast = baseline.Recipe is null ? null : ImmutableArray.CreateRange(baseline.Recipe.Select(r =>
            new NativeReagentForecast(r.Id, Units(r.Quantity.Min), Units(r.Quantity.Max),
                (decimal)r.Quantity.PotencyDivisor, r.Quantity.Inherent, r.Food,
                Units(r.Quantity.GetAmount((float)b.Potency)), Units(r.Quantity.GetAmount((float)stats.Potency)))).ToArray());
        IReadOnlyList<AllocatedReagentAmount>? allocated = null;
        decimal? foodTotal = null;
        decimal? otherTotal = null;
        var unavailable = false;
        if (baseline.Recipe != null)
        {
            if (GenomeChemistryAllocator.TryAllocate(baseline.Recipe, (float)stats.Potency,
                    stats.FoodSubstances, stats.OtherSubstances, out allocated))
            {
                foodTotal = allocated.Where(r => r.Food).Sum(r => Units(r.Amount));
                otherTotal = allocated.Where(r => !r.Food).Sum(r => Units(r.Amount));
            }
            else
            {
                // Invalid/overflow/undefined allocation cannot promise an augmented
                // fruit. The runtime keeps native potency-only output if representable.
                unavailable = true;
                var (nativeOther, nativeFood) = NativeTotals(stats.Potency);
                if (reagentForecast!.All(r => r.AfterPotency >= 0) && nativeFood >= 0 && nativeOther >= 0 &&
                    nativeFood + nativeOther <= int.MaxValue / 100m)
                {
                    foodTotal = nativeFood;
                    otherTotal = nativeOther;
                }
            }
        }

        // The native extractor runs seed terms per actually rolled fruit. Its machine/roll
        // is unknown at analysis time, so don't invent a fixed count or call those terms pending.
        var pending = ImmutableArray.CreateRange(evaluation.PendingGameplayEffects
            .Where(effect => !SelectorSeedExtractionRules.Supports(effect.Term) &&
                !SelectorChemicalStabilityRules.Supports(effect.EffectId, effect.Term) &&
                !SelectorRipenessRules.Supports(effect.EffectId, effect.Term) &&
                !SelectorAgingRules.Supports(effect.EffectId, effect.Term) &&
                !(b.WaterConsumption.HasValue && SelectorEnvironmentRules.SupportsSleep(effect.EffectId, effect.Term) &&
                  SelectorEnvironmentRules.IsSleepEffect(EffectCatalog.ById[effect.EffectId]))).ToArray());
        return new(b, projected, reagentForecast, foodTotal, otherTotal,
            pending, evaluation.IgnoredStaleSelection, allocated, unavailable);

        (decimal Other, decimal Food) NativeTotals(decimal potency)
        {
            decimal other=0, food=0;
            if (baseline.Recipe is null) return (0,0);
            foreach (var r in baseline.Recipe)
            {
                var amount = Units(r.Quantity.GetAmount((float)potency));
                if (r.Food) food+=amount; else other+=amount;
            }
            return (other,food);
        }
    }
}
