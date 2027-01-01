using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Read-only planning feedback; these estimates neither change genes nor claim a confirmed harvest.</summary>
public static class SelectorForecastInsights
{
    // Standard healthy tray: 15s scheduled growth cycle, 80% chance to advance age.
    // The native production clock checks age difference strictly GREATER than Production.
    // Self-harvest consumes the ready crop on the subsequent cycle.
    public static decimal? ExpectedFruitPerMinute(GamePlantStats stats)
    {
        if (stats.HarvestMode is not (HarvestType.Repeat or HarvestType.SelfHarvest) ||
            stats.Production < 0 || stats.Production >= int.MaxValue || stats.Yield < 0)
            return null;
        var ageTicks = decimal.Floor(stats.Production) + 1m;
        var scheduledCycles = ageTicks / .8m + (stats.HarvestMode == HarvestType.SelfHarvest ? 1m : 0m);
        return (stats.Yield * 4m) / scheduledCycles;
    }

    /// <summary>Warn only when a valid draft would turn a currently productive plant into a zero-yield one.</summary>
    public static bool WillLoseYield(GamePlantStats current, GameGenomeForecast? draft) =>
        current.Yield > 0m && draft is { IgnoredStaleSelection: false, Projected.Yield: 0m };

    /// <summary>Native seedlessness and the selector's seedless node both prohibit extraction.
    /// Use the currently selected nodes, never a speculative unchosen node.</summary>
    public static bool IsSeedExtractionBlocked(bool nativeSeedless, GenomeMap map, IEnumerable<string> selected) =>
        nativeSeedless || selected.Any(id => map.NodesById.TryGetValue(id, out var node) &&
            node.Kind == NodeKind.Keystone && node.PropertyId == "seedless");

    /// <summary>Compare the current draft with and without a single unowned node. This
    /// does not price, connect or buy the route. Non-numeric and unknown lifecycle hooks
    /// are deliberately not called useless just because they are absent from the forecast.</summary>
    public static bool IsNumericallyInactive(GameGenomeBaseline baseline, GenomeMap map,
        IReadOnlyCollection<string> owned, IReadOnlyCollection<string> plan, GenomeNode candidate,
        int? priorHarvests, HarvestType? mode, bool? legacyMode, float? toxinLevel = null)
    {
        if (owned.Contains(candidate.Id) || candidate.Kind is not (NodeKind.Minor or NodeKind.Major or NodeKind.Keystone) ||
            candidate.PropertyId is not { } property || !EffectCatalog.ById.TryGetValue(property, out var effect) ||
            effect.Terms.Count == 0 || effect.Terms.Any(t => t.NeedsGameplayHook ||
                t.Target is EffectTarget.SeedsPerHarvest or EffectTarget.SingleHarvest ||
                t.Operation == EffectOp.HarvestLinear && !priorHarvests.HasValue))
            return false;

        var without = plan.Where(id => id != candidate.Id).ToArray();
        // An old-species forecast is not meaningful when a transition is being planned.
        if (without.Any(id => !map.NodesById.TryGetValue(id, out var n) || n.Kind == NodeKind.Transition))
            return false;
        var with = without.Append(candidate.Id).ToArray();
        GameGenomeForecast Forecast(string[] draft) => GameGenomeAdapter.ForecastObservedToxins(baseline, map,
            LearnedGenome.ForMap(map, owned.Concat(draft), harvestMode:
                SelectorHarvestOrder.AfterPurchaseMode(map, owned, draft, mode, legacyMode)), priorHarvests, toxinLevel);
        var original = Forecast(without);
        var projected = Forecast(with);
        return !original.IgnoredStaleSelection && !projected.IgnoredStaleSelection &&
               !original.ChemistryAllocationUnavailable && !projected.ChemistryAllocationUnavailable &&
               original.Projected == projected.Projected &&
               original.ProjectedFoodTotal == projected.ProjectedFoodTotal &&
               original.ProjectedOtherTotal == projected.ProjectedOtherTotal;
    }
}
