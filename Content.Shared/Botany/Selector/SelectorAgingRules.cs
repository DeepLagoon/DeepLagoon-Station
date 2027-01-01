using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Half-rate biological wear earned prospectively by actual native age advances.</summary>
public static class SelectorAgingRules
{
    public static bool Supports(string effectId, EffectTerm term) => effectId == "slowaging" &&
        term.Target == EffectTarget.AgingAfterHarvest && term.Operation == EffectOp.Multiply &&
        term.Value == 0.5m && term.When == Condition.Always && term.NeedsGameplayHook;

    public static bool HasLearnedSlowAging(GenomeMap map, string round, string species,
        IReadOnlyCollection<string> owned)
    {
        if (map.RoundSeed != round || map.SpeciesId != species || !owned.Contains("root"))
            return false;
        var active = false;
        foreach (var id in owned)
        {
            // No per-growth-cycle dictionary allocation; normal plants never reach this gate.
            GenomeNode? node = null;
            foreach (var candidate in map.Nodes)
            {
                if (candidate.Id != id)
                    continue;
                node = candidate;
                break;
            }
            if (node is null || node.Kind == NodeKind.Transition)
                return false;
            if (node.Kind == NodeKind.Root)
                continue;
            if (node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect) ||
                effect.Kind != node.Kind)
                return false;

            foreach (var term in effect.Terms)
                active |= Supports(effect.Id, term);
        }
        return active;
    }

    /// <summary>Each positive chronological tick defers half a wear tick. A backwards
    /// adjustment is a reset, and unsupported or already damaged clock data fails closed.</summary>
    public static int EarnHalfTicks(int priorDiscount, int previousAge, int currentAge)
    {
        if (previousAge < 0 || currentAge < previousAge || priorDiscount < 0 ||
            priorDiscount > previousAge)
            return 0;
        var increment = (long) currentAge - previousAge;
        return (int) Math.Min(currentAge, priorDiscount + increment);
    }

    public static double WearAge(int age, int halfTicksDeferred) =>
        halfTicksDeferred < 0 || halfTicksDeferred > age ? age : age - halfTicksDeferred / 2d;
}
