using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Precedence between the explicit harvest modes. A legacy bool is read only as
/// fallback for Last/Regeneration; no purchase chronology or ordinary gene is stored.</summary>
public static class SelectorHarvestOrder
{
    public static HarvestType? ResolveMode(GenomeMap map, IEnumerable<string> owned,
        HarvestType? stored, bool? legacy = null)
    {
        var (last, regen, selfHarvest) = Find(map, owned);
        if (stored is HarvestType.NoRepeat && last || stored is HarvestType.Repeat && regen ||
            stored is HarvestType.SelfHarvest && selfHarvest)
            return stored;
        // Missing/invalid metadata never grants an unlearned mode. Where several effects
        // exist without known acquisition history, use the same precedence as one atomic batch.
        if (selfHarvest)
            return HarvestType.SelfHarvest;
        if (last && regen)
            return legacy == true ? HarvestType.NoRepeat : HarvestType.Repeat;
        if (last)
            return HarvestType.NoRepeat;
        return regen ? HarvestType.Repeat : null;
    }

    public static HarvestType? AfterPurchaseMode(GenomeMap map, IEnumerable<string> owned,
        IEnumerable<string> acquired, HarvestType? previous, bool? legacy = null)
    {
        var (hadLast, hadRegen, hadSelf) = Find(map, owned);
        var (newLast, newRegen, newSelf) = Find(map, acquired);
        if (newSelf && !hadSelf)
            return HarvestType.SelfHarvest;
        if (newRegen && !hadRegen)
            return HarvestType.Repeat;
        if (newLast && !hadLast)
            return HarvestType.NoRepeat;
        return ResolveMode(map, owned, previous, legacy);
    }

    public static bool HasSelfHarvest(GenomeMap map, IEnumerable<string> owned) => Find(map, owned).SelfHarvest;

    // Compatibility mirror for saves from phase27. SelfHarvest cannot be represented by a bool.
    public static bool? LegacyBit(HarvestType? mode) => mode switch
    {
        HarvestType.NoRepeat => true,
        HarvestType.Repeat => false,
        _ => null
    };
    public static bool? Resolve(GenomeMap map, IEnumerable<string> owned, bool? stored) =>
        LegacyBit(ResolveMode(map, owned, null, stored));
    public static bool? AfterPurchase(GenomeMap map, IEnumerable<string> owned, IEnumerable<string> acquired, bool? previous) =>
        LegacyBit(AfterPurchaseMode(map, owned, acquired, null, previous));

    private static (bool Last, bool Regen, bool SelfHarvest) Find(GenomeMap map, IEnumerable<string> ids)
    {
        var selected = ids as IReadOnlySet<string> ?? ids.ToHashSet(StringComparer.Ordinal);
        var last = false;
        var regen = false;
        var selfHarvest = false;
        foreach (var node in map.Nodes)
        {
            if (!selected.Contains(node.Id))
                continue;
            if (node.Kind == NodeKind.Keystone && node.PropertyId == "last") last = true;
            if (node.Kind == NodeKind.Keystone && node.PropertyId == "regen") regen = true;
            if (node.Kind == NodeKind.Unique && node.PropertyId == "selfharvest") selfHarvest = true;
        }
        return (last, regen, selfHarvest);
    }
}
