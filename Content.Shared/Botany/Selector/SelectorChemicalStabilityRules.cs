using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>One narrowly supported selector hook. Selection is validated against the server's
/// actual round/species map. Never used for adding chemicals, crossing, or species mutations.</summary>
public static class SelectorChemicalStabilityRules
{
    public static bool Supports(string effectId, EffectTerm term) => effectId == "stable" &&
        term.Target == EffectTarget.RandomCompositionChange && term.Operation == EffectOp.Set &&
        term.Value == 0m && term.When == Condition.Always && term.NeedsGameplayHook;

    public static bool BlocksExistingQuantityChange(GenomeMap map, string round, string species,
        IReadOnlyCollection<string> owned)
    {
        if (map.RoundSeed != round || map.SpeciesId != species || !owned.Contains("root"))
            return false;
        var byId = map.NodesById;
        var active = false;
        foreach (var id in owned)
        {
            // Validate every owned node even after finding stability (no partial stale result).
            if (!byId.TryGetValue(id, out var node) || node.Kind == NodeKind.Transition)
                return false;
            if (node.Kind == NodeKind.Root)
                continue;
            if (node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect) ||
                effect.Kind != node.Kind)
                return false;
            active |= effect.Terms.Any(term => Supports(effect.Id, term));
        }
        return active;
    }
}
