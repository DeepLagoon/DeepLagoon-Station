using System.Collections.Immutable;
using System.Linq;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Components;
namespace Content.Shared.Botany.Selector.Effects;

// Amounts are pre-potency aggregate inputs, not already-scaled fruit chemistry.
public sealed record GenomeBaseSample(string SpeciesId, decimal Yield, decimal Potency,
    decimal MaturationCycles, decimal HarvestInterval, decimal Lifespan,
    decimal OtherBeforePotency, decimal FoodBeforePotency, decimal WaterPerCycle,
    decimal FeedPerCycle, decimal ToxinTolerance, decimal FreshnessMinutes,
    decimal SeedsPerHarvest, bool SingleHarvest, decimal RecoveryMultiplier,
    decimal TemperatureRangeK)
{
    public GenomeBaseSample(string speciesId, decimal yield, decimal potency, decimal maturationCycles,
        decimal harvestInterval, decimal lifespan, decimal otherBeforePotency, decimal foodBeforePotency,
        decimal waterPerCycle, decimal feedPerCycle, decimal toxinTolerance, decimal freshnessMinutes,
        decimal seedsPerHarvest, bool singleHarvest)
        : this(speciesId, yield, potency, maturationCycles, harvestInterval, lifespan, otherBeforePotency,
            foodBeforePotency, waterPerCycle, feedPerCycle, toxinTolerance, freshnessMinutes,
            seedsPerHarvest, singleHarvest, 1m, 0m) { }
}

public sealed record GenomeStats(decimal Yield, decimal Potency, decimal MaturationCycles,
    decimal HarvestInterval, decimal Lifespan, decimal OtherSubstances, decimal FoodSubstances,
    decimal WaterPerCycle, decimal FeedPerCycle, decimal ToxinTolerance,
    decimal FreshnessMinutes, decimal SeedsPerHarvest, bool SingleHarvest, decimal RecoveryMultiplier,
    decimal TemperatureRangeK)
{
    public GenomeStats(decimal yield, decimal potency, decimal maturationCycles, decimal harvestInterval,
        decimal lifespan, decimal otherSubstances, decimal foodSubstances, decimal waterPerCycle,
        decimal feedPerCycle, decimal toxinTolerance, decimal freshnessMinutes, decimal seedsPerHarvest,
        bool singleHarvest)
        : this(yield, potency, maturationCycles, harvestInterval, lifespan, otherSubstances, foodSubstances,
            waterPerCycle, feedPerCycle, toxinTolerance, freshnessMinutes, seedsPerHarvest, singleHarvest, 1m, 0m) { }
}

public sealed record LearnedGenome(string RoundSeed, string SpeciesId, IReadOnlyCollection<string> NodeIds)
{
    public bool? HarvestSingleOverride { get; init; }
    public HarvestType? HarvestModeOverride { get; init; }
    public static LearnedGenome ForMap(GenomeMap map, IEnumerable<string> nodeIds, bool? harvestOverride = null,
        HarvestType? harvestMode = null) => new(map.RoundSeed, map.SpeciesId, ImmutableArray.CreateRange(nodeIds))
        { HarvestSingleOverride = harvestOverride, HarvestModeOverride = harvestMode };
}

public sealed record PendingGameplayEffect(string EffectId, EffectTerm Term);

public sealed record GenomeEvaluation(GenomeStats Stats,
    IReadOnlyList<PendingGameplayEffect> PendingGameplayEffects, bool IgnoredStaleSelection);

// Optional game-native evaluation uses a real reagent calculation, nullable-output masks,
// raw native cycle thresholds, and does not invent an unknown harvest count.
public sealed record NativeGenomeProfile(Func<decimal, (decimal Other, decimal Food)> CalculateChemistry,
    IReadOnlySet<EffectTarget> MissingTargets, bool HarvestCountKnown, bool? ModerateToxins = null);

public static class GenomeEvaluator
{
    // Preserve the first five crops (0..4 prior harvests), then taper smoothly:
    // derivative is continuous at four and approaches eight effective harvests.
    // The physical history is never modified, and every later harvest still improves output.
    private static decimal EffectiveHarvestHistory(int priorHarvests) =>
        priorHarvests <= 4 ? priorHarvests : 4m + 4m * (priorHarvests - 4m) / priorHarvests;

    public static GenomeEvaluation Evaluate(GenomeBaseSample sample, GenomeMap map,
        LearnedGenome selection, int priorHarvests = 0, NativeGenomeProfile? native = null)
    {
        if (sample is null) throw new ArgumentException("Value cannot be null.", nameof(sample));
        if (map is null) throw new ArgumentException("Value cannot be null.", nameof(map));
        if (selection is null) throw new ArgumentException("Value cannot be null.", nameof(selection));
        if (selection.NodeIds is null) throw new ArgumentException("Value cannot be null.", nameof(selection.NodeIds));
        if (!string.Equals(sample.SpeciesId, map.SpeciesId, StringComparison.Ordinal))
            throw new ArgumentException("Sample and map species must agree.", nameof(map));
        if (priorHarvests < 0)
            throw new ArgumentOutOfRangeException(nameof(priorHarvests));
        var stale = !string.Equals(selection.SpeciesId, map.SpeciesId, StringComparison.Ordinal)
            || !string.Equals(selection.RoundSeed, map.RoundSeed, StringComparison.Ordinal);

        // Only this map's learned node IDs are accepted; never replay stale nodes on a new species.
        var definitions = new List<EffectDefinition>();
        if (!stale)
        {
            var nodes = map.NodesById;
            foreach (var id in selection.NodeIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                if (!nodes.TryGetValue(id, out var node))
                    throw new ArgumentException($"Unknown node ID: {id}", nameof(selection));
                if (node.Kind is NodeKind.Root or NodeKind.Transition)
                    continue;
                if (node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId, out var definition)
                    || definition.Kind != node.Kind)
                    throw new ArgumentException($"Invalid property for node: {id}", nameof(map));
                definitions.Add(definition);
            }
        }

        // Every call starts from the immutable, unmodified sample. Never read a previous preview/result.
        var values = new Dictionary<EffectTarget, decimal>
        {
            [EffectTarget.Yield] = sample.Yield,
            [EffectTarget.Potency] = sample.Potency,
            [EffectTarget.MaturationCycles] = sample.MaturationCycles,
            [EffectTarget.HarvestInterval] = sample.HarvestInterval,
            [EffectTarget.Lifespan] = sample.Lifespan,
            [EffectTarget.ExistingOtherSubstances] = sample.OtherBeforePotency,
            [EffectTarget.ExistingFoodSubstances] = sample.FoodBeforePotency,
            [EffectTarget.WaterPerCycle] = sample.WaterPerCycle,
            [EffectTarget.FeedPerCycle] = sample.FeedPerCycle,
            [EffectTarget.ToxinTolerance] = sample.ToxinTolerance,
            [EffectTarget.FreshnessMinutes] = sample.FreshnessMinutes,
            [EffectTarget.SeedsPerHarvest] = sample.SeedsPerHarvest,
            [EffectTarget.SingleHarvest] = sample.SingleHarvest ? 1m : 0m,
            [EffectTarget.HealthRecoveryRate] = sample.RecoveryMultiplier,
            [EffectTarget.TemperatureToleranceSpanK] = sample.TemperatureRangeK
        };
        if (values.Values.Any(v => v < 0))
            throw new ArgumentOutOfRangeException(nameof(sample), "Baseline stats cannot be negative.");

        var pending = new List<PendingGameplayEffect>();
        var postRound = new List<EffectTerm>();
        var afterNativeChemistry = new List<EffectTerm>();
        foreach (var definition in definitions.Where(d => d.Kind == NodeKind.Minor))
            EvaluateDefinition(definition);
        // A pre-existing out-of-design-range native sample is not silently downgraded.
        values[EffectTarget.Potency] = Math.Min(native is null ? 100m : Math.Max(100m, sample.Potency), values[EffectTarget.Potency]);
        var minYield = native is null ? 1m : 0m;
        values[EffectTarget.Yield] = Math.Max(minYield, values[EffectTarget.Yield]);
        if (native is null)
        {
            var potencyFactor = 1m + values[EffectTarget.Potency] / 100m;
            values[EffectTarget.ExistingOtherSubstances] *= potencyFactor;
            values[EffectTarget.ExistingFoodSubstances] *= potencyFactor;
        }
        else
        {
            // Game formula is per existing reagent; do not apply the browser's scalar.
            var chemistry = native.CalculateChemistry(values[EffectTarget.Potency]);
            values[EffectTarget.ExistingOtherSubstances] = chemistry.Other;
            values[EffectTarget.ExistingFoodSubstances] = chemistry.Food;
            foreach (var term in afterNativeChemistry)
                Apply(term);
        }

        foreach (var definition in definitions.Where(d => d.Kind is NodeKind.Major or NodeKind.Keystone or NodeKind.Unique)
                     .DistinctBy(d => d.Id).OrderBy(d => d.EvaluationOrder).ThenBy(d => d.Id, StringComparer.Ordinal))
            EvaluateDefinition(definition);

        // V5.1 rounds before checking intense, including an already rounded interval.
        values[EffectTarget.Yield] = Math.Max(minYield, Math.Floor(values[EffectTarget.Yield]));
        // Native Production/Maturation are FLOAT thresholds (not rounded browser counters).
        decimal Cycle(decimal v) => Math.Max(1m, native is null ? Math.Ceiling(v) : v);
        values[EffectTarget.HarvestInterval] = Cycle(values[EffectTarget.HarvestInterval]);
        values[EffectTarget.MaturationCycles] = Cycle(values[EffectTarget.MaturationCycles]);
        foreach (var term in postRound)
            if (values[EffectTarget.Yield] <= 3m)
                Apply(term);
        values[EffectTarget.HarvestInterval] = Cycle(values[EffectTarget.HarvestInterval]);
        var minConsumption = native is null ? .1m : 0m;
        values[EffectTarget.WaterPerCycle] = Math.Max(minConsumption, values[EffectTarget.WaterPerCycle]);
        values[EffectTarget.FeedPerCycle] = Math.Max(minConsumption, values[EffectTarget.FeedPerCycle]);
        values[EffectTarget.SeedsPerHarvest] = Math.Floor(values[EffectTarget.SeedsPerHarvest]);

        // Preserve all numerical terms from both key nodes. Only their conflicting SET
        // of harvest mode depends on actual acquisition order; absent legacy data favours repeat.
        if (!stale && (native == null || !native.MissingTargets.Contains(EffectTarget.SingleHarvest)) &&
            SelectorHarvestOrder.ResolveMode(map, selection.NodeIds, selection.HarvestModeOverride,
                selection.HarvestSingleOverride) is { } mode)
            values[EffectTarget.SingleHarvest] = mode == HarvestType.NoRepeat ? 1m : 0m;

        return new(new GenomeStats(values[EffectTarget.Yield], values[EffectTarget.Potency],
            values[EffectTarget.MaturationCycles], values[EffectTarget.HarvestInterval], values[EffectTarget.Lifespan],
            values[EffectTarget.ExistingOtherSubstances], values[EffectTarget.ExistingFoodSubstances],
            values[EffectTarget.WaterPerCycle], values[EffectTarget.FeedPerCycle], values[EffectTarget.ToxinTolerance],
            values[EffectTarget.FreshnessMinutes], values[EffectTarget.SeedsPerHarvest],
            values[EffectTarget.SingleHarvest] != 0m, values[EffectTarget.HealthRecoveryRate],
            values[EffectTarget.TemperatureToleranceSpanK]), ImmutableArray.CreateRange(pending), stale);

        void EvaluateDefinition(EffectDefinition definition)
        {
            foreach (var term in definition.Terms)
            {
                // Native conditional chemistry needs a known observation of this batch.
                // Missing components and browser/seed previews remain pending.
                var nativeHook = native != null && (SelectorEnvironmentRules.IsNumericNativeTerm(definition.Id, term) ||
                    native.ModerateToxins.HasValue && SelectorStressRules.Supports(definition.Id, term));
                if (term.NeedsGameplayHook && !nativeHook || native != null &&
                    (native.MissingTargets.Contains(term.Target) ||
                    (!native.HarvestCountKnown && term.Operation == EffectOp.HarvestLinear)))
                {
                    pending.Add(new(definition.Id, term));
                    continue;
                }
                // A flat aggregate bonus is a DESIGN forecast only, after native reagent amounts.
                // No change is made to any individual Min/Max/Divisor.
                if (native != null && definition.Kind == NodeKind.Minor &&
                    term.Target is EffectTarget.ExistingOtherSubstances or EffectTarget.ExistingFoodSubstances or EffectTarget.ExistingSubstances)
                {
                    afterNativeChemistry.Add(term);
                    continue;
                }
                switch (term.When)
                {
                    case Condition.Always:
                        Apply(term);
                        break;
                    case Condition.PotencyAbove75:
                        if (values[EffectTarget.Potency] > 75m)
                            Apply(term);
                        break;
                    case Condition.RoundedYieldAtMost3:
                        postRound.Add(term);
                        break;
                    case Condition.ModerateToxins when SelectorStressRules.Supports(definition.Id, term):
                        if (native?.ModerateToxins == true)
                            Apply(term);
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported condition {term.When}; requires explicit handling.");
                }
            }
        }

        void Apply(EffectTerm term)
        {
            const EffectTarget other = EffectTarget.ExistingOtherSubstances;
            const EffectTarget food = EffectTarget.ExistingFoodSubstances;
            if (term.Operation is EffectOp.ScaleDominantGroup or EffectOp.ScaleSmallerGroup)
            {
                if (term.Target != EffectTarget.ExistingSubstances)
                    throw new InvalidOperationException("Group scaling requires existing substances.");
                // Tie-breaking is explicitly inherited from V5.1: dominant chooses other, smaller chooses food.
                var chooseOther = term.Operation == EffectOp.ScaleDominantGroup
                    ? values[other] >= values[food] : values[other] < values[food];
                values[other] *= chooseOther ? term.Value : term.Secondary;
                values[food] *= chooseOther ? term.Secondary : term.Value;
                return;
            }
            if (term.Target == EffectTarget.ExistingSubstances)
            {
                ApplyTo(other, term);
                ApplyTo(food, term);
                return;
            }
            ApplyTo(term.Target, term);
        }

        void ApplyTo(EffectTarget target, EffectTerm term)
        {
            if (native != null && native.MissingTargets.Contains(target))
                return; // Cannot create a missing reagent group.
            if (!values.TryGetValue(target, out var current))
                throw new InvalidOperationException($"Unsupported numerical target {target}; requires explicit handling.");
            values[target] = term.Operation switch
            {
                EffectOp.Add => current + term.Value,
                EffectOp.Multiply => current * term.Value,
                EffectOp.Set => term.Value,
                EffectOp.HarvestLinear => current * (term.Value + term.Secondary * EffectiveHarvestHistory(priorHarvests)),
                _ => throw new InvalidOperationException($"Unsupported operation {term.Operation}")
            };
        }
    }
}
