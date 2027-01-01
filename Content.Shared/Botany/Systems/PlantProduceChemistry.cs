using System;
using System.Collections.Generic;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Systems;

/// <summary>Validates and writes the derived contents of one fruit, not its genotype.</summary>
public static class PlantProduceChemistry
{
    /// <summary>Validate the native conversion and addition before using the existing
    /// FixedPoint2 formula. Invalid numeric recipes may not wrap and promise chemistry.
    /// </summary>
    public static bool TryGetNativeAmount(PlantChemQuantity quantity, float potency, out FixedPoint2 amount)
    {
        amount = default;
        if (!float.IsFinite(potency) || !float.IsFinite(quantity.PotencyDivisor) || quantity.Min > quantity.Max)
            return false;
        if (quantity.SynthesisTerms != null)
        {
            try
            {
                amount = quantity.GetAmount(potency);
                return amount >= FixedPoint2.Zero;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
        if (quantity.PotencyDivisor > 0f && potency > 0f)
        {
            var extra = potency / quantity.PotencyDivisor;
            // FixedPoint2.New(float) scales in float, then converts to int. Guard
            // the actual scaled value (not a double approximation of its rounding).
            var scaled = extra * 100f;
            if (!float.IsFinite(scaled) || (double)scaled > int.MaxValue)
                return false;
            var delta = FixedPoint2.New(extra);
            if (delta.Value < 0 || (long)quantity.Min.Value + delta.Value > int.MaxValue)
                return false;
        }
        amount = quantity.GetAmount(potency);
        return true;
    }

    /// <summary>Accept exactly the original recipe keys, no duplicate, negative, positive output
    /// on zero native weight or FixedPoint total overflow. All checks precede any solution write.</summary>
    public static bool IsValidAllocation(IReadOnlyList<PlantChemistryAmount> amounts,
        IReadOnlyDictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> recipe,
        float potency, out int totalCents)
    {
        totalCents = 0;
        if (!float.IsFinite(potency) || amounts.Count != recipe.Count)
            return false;

        var seen = new HashSet<ProtoId<ReagentPrototype>>();
        long total = 0;
        foreach (var item in amounts)
        {
            if (!seen.Add(item.Id) || !recipe.TryGetValue(item.Id, out var quantity) || item.Amount.Value < 0 ||
                !TryGetNativeAmount(quantity, potency, out var native))
                return false;
            if (native.Value < 0 || native.Value == 0 && item.Amount.Value > 0)
                return false;
            total += item.Amount.Value;
            if (total > int.MaxValue)
                return false;
        }

        totalCents = (int)total;
        return true;
    }

    /// <summary>Original growth behaviour extends capacity by the produced amount. Clamp just
    /// capacity near its representable maximum rather than wrapping. The output itself must
    /// fit FixedPoint2; failure leaves the pre-existing solution unchanged.</summary>
    public static bool TryFill(Solution solution,
        IReadOnlyDictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> recipe,
        float potency, IReadOnlyList<PlantChemistryAmount> amounts)
    {
        if (solution.MaxVolume.Value < 0 || !IsValidAllocation(amounts, recipe, potency, out var total))
            return false;

        var capacity = FixedPoint2.FromCents((int)Math.Min(int.MaxValue, (long)solution.MaxVolume.Value + total));
        solution.RemoveAllSolution();
        solution.MaxVolume = capacity;
        foreach (var item in amounts)
            solution.AddReagent(item.Id, item.Amount);
        return true;
    }
}
