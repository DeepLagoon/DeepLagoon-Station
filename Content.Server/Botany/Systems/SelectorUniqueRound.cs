using System.Collections.Immutable;
using System.Linq;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

internal sealed class SelectorUniqueRound
{
    private readonly Dictionary<(string Species, string Property), ImmutableSortedDictionary<string,int>> _prices = new();
    private readonly Dictionary<string, GenomeMap> _maps = new(StringComparer.Ordinal);

    internal SelectorUniqueRound(IEnumerable<SelectorUniqueRulePrototype> rules,
        Func<string, string, bool> eligible, Func<string, bool> reagentExists)
    {
        foreach (var group in rules.GroupBy(rule => (rule.Species, rule.Property)))
        {
            var rule = group.First();
            if (group.Count() != 1 || string.IsNullOrWhiteSpace(rule.Species) ||
                !EffectCatalog.UniqueProperties.Any(p => p.Id == rule.Property) ||
                !eligible(rule.Species, rule.Property) || rule.CostCents is not { Count: > 0 } cost ||
                rule.Property is ("selfharvest" or "sleep") && cost.Count != 2 ||
                rule.Property == "synthesis" && cost.Count != 3 ||
                cost.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Trim() != pair.Key ||
                    pair.Key == "UnstableMutagen" || pair.Value <= 0 || !reagentExists(pair.Key)) ||
                cost.Values.Sum(value => (long)value) > int.MaxValue)
                continue;

            _prices.Add(group.Key, cost.ToImmutableSortedDictionary(StringComparer.Ordinal));
        }
    }

    internal GenomeMap Map(GenomeMap ordinary)
    {
        if (_maps.TryGetValue(ordinary.SpeciesId, out var cached))
            return cached;
        var map = GenomeUniqueLeaves.AttachConfiguredLeaves(ordinary, EffectCatalog.UniqueProperties
            .Where(property => (_prices.ContainsKey((ordinary.SpeciesId, property.Id)) || _prices.ContainsKey(("*", property.Id)))));
        _maps.Add(ordinary.SpeciesId, map);
        return map;
    }

    internal SelectorUniqueQuote? Quote(SelectorPurchaseView view, SelectorPurchaseRequest request)
    {
        if (GenomePurchaseGate.ValidateRequest(view, request) != SelectorPrepareError.None ||
            request.OrderedPlan.Count != 1 || !_maps.TryGetValue(view.Map.SpeciesId, out var map) ||
            !ReferenceEquals(view.Map, map))
            return null;
        var id = request.OrderedPlan[0];
        if (request.PathTarget != null && request.PathTarget != id || view.Owned.Contains(id))
            return null;
        var node = map.Nodes.FirstOrDefault(n => n.Id == id && n.Kind == NodeKind.Unique);
        if (node?.PropertyId == null || (!_prices.TryGetValue((map.SpeciesId, node.PropertyId), out var cost) && !_prices.TryGetValue(("*", node.PropertyId), out cost)))
            return null;
        return new(view.Identity, map, id, cost);
    }
}

internal sealed record SelectorUniqueQuote(SelectorPurchaseIdentity Identity, GenomeMap Map, string Node,
    ImmutableSortedDictionary<string,int> CostCents);
