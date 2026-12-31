using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

public readonly record struct SeedExtractionResult(int Count, bool PreventExtraction, bool Applied);

/// <summary>Apply selector effects to the extractor's actual per-fruit native roll, not a fictional
/// number of seeds per harvest. Keep the existing identifier SeedsPerHarvest for saved/map compatibility.</summary>
public static class SelectorSeedExtractionRules
{
    private static readonly IReadOnlySet<EffectTarget> OtherTargets =
        new HashSet<EffectTarget>(Enum.GetValues<EffectTarget>().Where(t => t != EffectTarget.SeedsPerHarvest));

    public static bool Supports(EffectTerm term) => term.Target == EffectTarget.SeedsPerHarvest &&
        !term.NeedsGameplayHook && term.When == Condition.Always &&
        term.Operation is EffectOp.Add or EffectOp.Multiply or EffectOp.Set && term.Value >= 0m;

    // Native source used: for (var i = 0; i < random.NextFloat(min, max); i++).
    public static bool TryNativeCount(float rolled, out int count)
    {
        count = 0;
        var rounded = Math.Ceiling((double)rolled);
        if (!double.IsFinite(rounded) || rounded > int.MaxValue)
            return false;
        count = rounded <= 0 ? 0 : (int)rounded;
        return true;
    }

    public static bool TryEvaluate(GenomeMap map, string round, string species, IReadOnlyCollection<string> owned,
        int nativeCount, bool nativeSeedless, out SeedExtractionResult result)
    {
        // Native seedlessness is absolute, and never removed by selector upgrades.
        result = new(nativeSeedless ? 0 : Math.Max(0, nativeCount), nativeSeedless, false);
        if (nativeCount < 0 || map.RoundSeed != round || map.SpeciesId != species ||
            !owned.Contains("root"))
            return false;
        if (nativeSeedless)
            return true;

        var byId = map.NodesById;
        var hasSeedEffect = false;
        var seedless = false;
        foreach (var id in owned)
        {
            if (!byId.TryGetValue(id, out var node) || node.Kind == NodeKind.Transition)
                return false;
            if (node.Kind == NodeKind.Root)
                continue;
            if (node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect) ||
                effect.Kind != node.Kind)
                return false;
            foreach (var term in effect.Terms)
            {
                if (term.Target != EffectTarget.SeedsPerHarvest)
                    continue;
                if (!Supports(term))
                    return false; // No partial application of a future unsupported seed rule.
                hasSeedEffect = true;
                seedless |= term.Operation == EffectOp.Set && term.Value == 0m;
            }
        }
        if (!hasSeedEffect)
            return true;

        // Reuse the canonical evaluator for per-node minor bonuses, distinct major/key
        // properties, evaluation order and rounding. Mask every non-seed target.
        var sample = new GenomeBaseSample(species, 0m, 0m, 1m, 1m, 1m, 0m, 0m,
            0m, 0m, 0m, 0m, nativeCount, true);
        var profile = new NativeGenomeProfile(_ => (0m, 0m), OtherTargets, false);
        try
        {
            var evaluated = GenomeEvaluator.Evaluate(sample, map, LearnedGenome.ForMap(map, owned), 0, profile);
            var count = evaluated.Stats.SeedsPerHarvest;
            if (evaluated.IgnoredStaleSelection || count < 0m || count > int.MaxValue)
                return false;
            // "seedless" prevents extraction altogether, like native PlantTraitSeedless.
            result = seedless ? new(0, true, true) : new((int)count, false, true);
            return true;
        }
        // The pure numeric projection fails closed before touching or extracting any seed.
        catch (Exception)
        {
            return false;
        }
    }
}
