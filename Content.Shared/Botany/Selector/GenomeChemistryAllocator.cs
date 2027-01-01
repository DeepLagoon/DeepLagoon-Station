using Content.Shared.Botany.Systems;
using System.Collections.Immutable;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using Content.Shared.FixedPoint;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Derived output for one fruit, never a modified genetic recipe.</summary>
public readonly record struct AllocatedReagentAmount(string Id, bool Food, FixedPoint2 Amount);

/// <summary>Distribute the approved group-level effects across only positive, existing native
/// output. Largest remainder preserves exact cents with stable ordinal ties; no division by
/// zero, new reagent IDs, invented chemical types or mutation of Min/Max/Divisor.</summary>
public static class GenomeChemistryAllocator
{
    private readonly record struct Weighted(string Id, bool Food, int Cents);
    private readonly record struct Fraction(string Id, BigInteger Remainder);

    public static bool TryAllocate(IReadOnlyList<RecipeEntry> recipe, float effectivePotency,
        decimal targetFood, decimal targetOther, [NotNullWhen(true)] out IReadOnlyList<AllocatedReagentAmount>? result)
    {
        result = null;
        if (!float.IsFinite(effectivePotency) || !TryCents(targetFood, out var foodCents) ||
            !TryCents(targetOther, out var otherCents) ||
            (long)foodCents + otherCents > int.MaxValue)
            return false;

        var weighted = new List<Weighted>(recipe.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reagent in recipe)
        {
            if (string.IsNullOrEmpty(reagent.Id) || !ids.Add(reagent.Id) ||
                !PlantProduceChemistry.TryGetNativeAmount(reagent.Quantity, effectivePotency, out var amount) || amount.Value < 0)
                return false;
            weighted.Add(new(reagent.Id, reagent.Food, amount.Value));
        }

        var allocated = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!AllocateGroup(weighted.Where(w => w.Food), foodCents, allocated) ||
            !AllocateGroup(weighted.Where(w => !w.Food), otherCents, allocated))
            return false;

        result = ImmutableArray.CreateRange(weighted.OrderBy(w => w.Id, StringComparer.Ordinal).Select(w =>
            new AllocatedReagentAmount(w.Id, w.Food, FixedPoint2.FromCents(allocated[w.Id]))).ToArray());
        return true;
    }

    private static bool TryCents(decimal units, out int cents)
    {
        cents = 0;
        if (units < 0 || units > int.MaxValue / 100m)
            return false;
        // Never create a fractional cent beyond the forecast. This keeps the group
        // total conservative and aligns actual harvested and displayed quantities.
        cents = (int)decimal.Floor(units * 100m);
        return true;
    }

    private static bool AllocateGroup(IEnumerable<Weighted> source, int target,
        Dictionary<string, int> result)
    {
        var entries = source.ToArray();
        BigInteger native = BigInteger.Zero;
        foreach (var item in entries)
            native += item.Cents;

        if (native.IsZero)
        {
            // A present recipe entry with zero native output supplies no proportional basis.
            // If a flat group bonus nevertheless requests positive output, fail closed.
            if (target != 0)
                return false;
            foreach (var item in entries)
                result.Add(item.Id, 0);
            return true;
        }

        var fractions = new List<Fraction>();
        int distributed = 0;
        foreach (var item in entries)
        {
            if (item.Cents == 0)
            {
                result.Add(item.Id, 0);
                continue;
            }

            var floor = BigInteger.DivRem((BigInteger)target * item.Cents, native, out var remainder);
            var count = (int)floor;
            distributed += count; // Sum of floors is bounded by the validated target.
            result.Add(item.Id, count);
            fractions.Add(new(item.Id, remainder));
        }

        var remaining = target - distributed;
        if (remaining < 0 || remaining > fractions.Count)
            return false;
        foreach (var item in fractions.OrderByDescending(f => f.Remainder)
                     .ThenBy(f => f.Id, StringComparer.Ordinal).Take(remaining))
            result[item.Id]++;
        return true;
    }
}
