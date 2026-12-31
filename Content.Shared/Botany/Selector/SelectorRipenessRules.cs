using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Exact approved ripe hook; conditional yield only when a fresh physical batch is formed.</summary>
public static class SelectorRipenessRules
{
    public const int RequiredCycles=3;

    public static bool Supports(string effectId,EffectTerm term) => effectId=="ripe" &&
        term.Target==EffectTarget.Yield && term.Operation==EffectOp.Multiply &&
        term.Value==1.3m && term.When==Condition.WaitedThreeCyclesAfterRipening && term.NeedsGameplayHook;

    public static bool HasLearnedRipeness(GenomeMap map,string round,string species,IReadOnlyCollection<string> owned)
    {
        if (map.RoundSeed!=round || map.SpeciesId!=species || !owned.Contains("root"))
            return false;
        var byId=map.NodesById;
        var active=false;
        foreach(var id in owned)
        {
            if (!byId.TryGetValue(id,out var node) || node.Kind==NodeKind.Transition)
                return false;
            if (node.Kind==NodeKind.Root) continue;
            if (node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId,out var effect) ||
                effect.Kind!=node.Kind)
                return false;
            active |= effect.Terms.Any(term=>Supports(effect.Id,term));
        }
        return active;
    }

    /// <summary>Called exactly once, after normal selector yield and native YieldMod, before
    /// rolling a new list of actual produce. Overflow cannot wrap to an invalid count.</summary>
    public static int NewBatchAmount(int actualAmount,int cycles,bool learned)
    {
        if (!learned || cycles<RequiredCycles || actualAmount<=0)
            return actualAmount;
        // A 30% bonus must not round back to zero extra fruit on yields 1..3.
        // Preserve the original rounded bonus on all larger crops.
        var augmented=Math.Max(actualAmount+1m,Math.Floor(actualAmount*1.3m));
        return augmented>int.MaxValue ? actualAmount : (int)augmented;
    }
}
