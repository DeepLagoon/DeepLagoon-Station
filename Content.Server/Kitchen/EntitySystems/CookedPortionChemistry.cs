using System;
using System.Linq;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;

namespace Content.Server.Kitchen.EntitySystems;

/// <summary>One actually paid portion. Preserve the dish's intrinsic recipe chemistry,
/// remove the part already supplied by ordinary edible solids, and substitute the
/// actual consumed solids. Reagents separately spent as recipe inputs are not refunded.</summary>
internal sealed class CookedPortionChemistry
{
    private readonly Solution _actual = new();
    private readonly Solution _reference = new();
    internal bool HasIngredients { get; private set; }

    private readonly bool _thermalPreparation;

    internal CookedPortionChemistry(bool thermalPreparation = false)
    {
        _thermalPreparation = thermalPreparation;
    }

    // Match the native one-to-one ProteinCooking and EggCooking reactions.
    // Normalize both sides: an ingredient may already have reacted in the oven,
    // but its prototype reference still lists uncooked chemistry. Applying this
    // only to the actual solution would also grant an extra recipe-default dose.
    internal static ReagentId PreparedId(ReagentId id, bool thermalPreparation)
    {
        if (!thermalPreparation)
            return id;
        if (id.Prototype == "UncookedAnimalProteins")
            return new ReagentId("Protein", id.Data);
        if (id.Prototype == "Egg")
            return new ReagentId("EggCooked", id.Data);
        return id;
    }

    internal void Record(Solution actual, Solution? baseline)
    {
        HasIngredients = true;
        foreach (var (id, amount) in actual.Contents)
            _actual.AddReagent(PreparedId(id, _thermalPreparation), amount);
        if (baseline == null)
            return;
        foreach (var (id, amount) in baseline.Contents)
            _reference.AddReagent(PreparedId(id, _thermalPreparation), amount);
    }

    // Work in fixed-point cents, not rounded floating-point proportions.
    // Shares sum to the input exactly, even when resultCount exceeds the number of cents.
    internal static FixedPoint2 Share(FixedPoint2 amount, int index, int count) =>
        FixedPoint2.FromCents(amount.Value / count + (index < amount.Value % count ? 1 : 0));

    internal static Solution ShareOf(Solution solution, int index, int count)
    {
        var portion = new Solution();
        foreach (var (id, amount) in solution.Contents)
            portion.AddReagent(id, Share(amount, index, count));
        return portion;
    }

    // Null means the recipe used no externally fillable solid: keep the normal dish capacity.
    private long? _headroomCents;

    internal void RecordHeadroom(FixedPoint2 remaining)
    {
        _headroomCents = (_headroomCents ?? 0L) + remaining.Value;
    }

    internal FixedPoint2 MaxVolumeFor(FixedPoint2 native, FixedPoint2 occupied, int index, int count)
    {
        if (_headroomCents is not { } pool)
            return FixedPoint2.Max(native, occupied);

        // Allocate one paid budget across the whole batch, not once per result.
        var share = pool / count + (index < pool % count ? 1 : 0);
        var extra = Math.Min(share, Math.Max(0, native.Value - occupied.Value));
        return FixedPoint2.FromCents(occupied.Value + (int)extra);
    }

    // A construction graph defines the whole finished dish, not just the
    // ingredients it adds to a batch. Apply only the signed, net differences
    // across its consumed inputs so normal solids never get counted twice.
    internal bool ApplyNetChanges(Solution dish)
    {
        var changed = false;
        foreach (var (id, amount) in _reference.Contents)
        {
            var deficit = amount - _actual.GetReagentQuantity(id);
            if (deficit > FixedPoint2.Zero)
                changed |= dish.RemoveReagent(id, deficit) > FixedPoint2.Zero;
        }

        foreach (var (id, amount) in _actual.Contents)
        {
            var surplus = amount - _reference.GetReagentQuantity(id);
            if (surplus <= FixedPoint2.Zero)
                continue;

            var owned = new ReagentId(id.Prototype, id.Data?.Select(data => data.Clone()).ToList());
            dish.AddReagent(owned, surplus);
            changed = true;
        }

        return changed;
    }

    internal Solution Compose(Solution template, int index, int count)
    {
        var dish = template.Clone();
        foreach (var (id, amount) in _reference.Contents)
            dish.RemoveReagent(id, Share(amount, index, count));
        foreach (var (id, amount) in _actual.Contents)
        {
            // Different outputs own their reagent data lists. Do not aggregate by
            // prototype string: e.g. blood from different donors is different chemistry.
            var ownedId = new ReagentId(id.Prototype, id.Data?.Select(data => data.Clone()).ToList());
            dish.AddReagent(ownedId, Share(amount, index, count));
        }
        return dish;
    }
}
