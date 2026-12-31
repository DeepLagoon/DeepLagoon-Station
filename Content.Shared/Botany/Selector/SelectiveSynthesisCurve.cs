using System;
using System.Collections.Generic;
using Robust.Shared.Serialization;
using Content.Shared.FixedPoint;
using Content.Shared.Botany.Components;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Anonymous numerical contribution: no original reagent identity is retained.</summary>
[DataDefinition]
[Serializable, NetSerializable]
public partial struct SynthesisTerm
{
    [DataField] public FixedPoint2 Min;
    [DataField] public FixedPoint2 Max;
    [DataField] public float Divisor;

    public SynthesisTerm(FixedPoint2 min, FixedPoint2 max, float divisor)
    {
        Min = min;
        Max = max;
        Divisor = divisor;
    }

    public readonly FixedPoint2 Amount(float potency) => new PlantChemQuantity
        { Min = Min, Max = Max, PotencyDivisor = Divisor }.GetAmount(potency);
}

public sealed record SelectiveSynthesisCurve(string Selected, SynthesisTerm[] Terms, FixedPoint2 Min, FixedPoint2 Max)
{
    public static bool TryCreate(IReadOnlyList<RecipeEntry> recipe, string selected, out SelectiveSynthesisCurve? curve)
    {
        curve = null;
        if (recipe.Count == 0 || string.IsNullOrWhiteSpace(selected))
            return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var terms = new List<SynthesisTerm>(recipe.Count);
        var matched = false;
        long min = 0, max = 0;
        for (var i = 0; i < recipe.Count; i++)
        {
            var entry = recipe[i];
            var q = entry.Quantity;
            if (string.IsNullOrWhiteSpace(entry.Id) || !ids.Add(entry.Id) ||
                q.SynthesisTerms != null || q.Min < FixedPoint2.Zero || q.Max < q.Min ||
                !float.IsFinite(q.PotencyDivisor) || q.PotencyDivisor < 0f)
                return false;
            matched |= entry.Id == selected;
            // Consolidate the entire current recipe, including reagents acquired
            // through mutations or cross-pollination. Each validated entry contributes
            // exactly once at its current genetic min, max and potency divisor.
            terms.Add(new(q.Min, q.Max, q.PotencyDivisor));
            min += q.Min.Value;
            max += q.Max.Value;
            if (max > int.MaxValue)
                return false;
        }

        if (!matched || terms.Count == 0 || max == 0)
            return false;
        curve = new(selected, terms.ToArray(), FixedPoint2.FromCents((int)min), FixedPoint2.FromCents((int)max));
        return true;
    }

    public PlantChemQuantity ToQuantity(Robust.Shared.Prototypes.EntProtoId species)
    {
        double rate = 0;
        foreach (var term in Terms)
            if (term.Divisor > 0 && term.Min < term.Max)
                rate += 1d / term.Divisor;
        var divisor = rate > 0 ? (float)(1d / rate) : 1f;
        if (!float.IsFinite(divisor) || divisor <= 0f)
            throw new InvalidOperationException("Unrepresentable synthesis divisor.");
        return new()
        {
            Min=Min, Max=Max, PotencyDivisor=divisor, Inherent=true, SpeciesOnly=species,
            SynthesisTerms=(SynthesisTerm[])Terms.Clone(), SynthesisReferenceDivisor=divisor
        };
    }

    public FixedPoint2 Amount(float potency)
    {
        if (!float.IsFinite(potency))
            throw new ArgumentOutOfRangeException(nameof(potency));
        long cents = 0;
        foreach (var term in Terms)
            cents += term.Amount(potency).Value;
        return FixedPoint2.FromCents(checked((int)cents));
    }
}
