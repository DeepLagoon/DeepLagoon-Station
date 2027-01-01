using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.FixedPoint;

namespace Content.Shared.Botany.Systems;

/// <summary>Ordinary mutation rules; selector changes remain independent.</summary>
public static class PlantChemistryMutationRules
{
    public static PlantChemQuantity CreateWaste(int max, int divisor)
    {
        if (max is < 1 or > 4 || divisor is < 30 or > 100)
            throw new ArgumentOutOfRangeException();
        var quantity = new PlantChemQuantity
        {
            Min = FixedPoint2.New(1),
            Max = FixedPoint2.New(max),
            PotencyDivisor = divisor,
            Inherent = false,
        };
        return WithBaseline(quantity);
    }

    public static string? ChooseAbsent(IEnumerable<string> allowed, ISet<string> existing, Func<int,int> pick)
    {
        var choices = allowed.Distinct(StringComparer.Ordinal).Where(id => !existing.Contains(id)).ToArray();
        return choices.Length == 0 ? null : choices[pick(choices.Length)];
    }

    public static PlantChemQuantity WithBaseline(PlantChemQuantity q)
    {
        if (!q.MutationBaselineSet)
        {
            q.MutationBaselineSet = true;
            q.MutationBaselineMin = q.Min;
            q.MutationBaselineMax = q.Max;
            q.MutationBaselineDivisor = q.PotencyDivisor;
        }
        return q;
    }

    public static PlantChemQuantity Adjust(PlantChemQuantity value, int field, bool increase)
    {
        if (value.Min < FixedPoint2.Zero || value.Max < value.Min ||
            !float.IsFinite(value.PotencyDivisor) || value.PotencyDivisor < 0)
            return value;
        var q = WithBaseline(value);
        long direction = increase ? 1 : -1;
        switch (field)
        {
            case 0:
                var minCap = Math.Min((long)q.Max.Value, (long)q.MutationBaselineMin.Value + 100);
                var nextMin = increase
                    ? Math.Max(q.Min.Value, Math.Min((long)q.Min.Value + 50, minCap))
                    : Math.Max(0, (long)q.Min.Value - 50);
                q.Min = FixedPoint2.FromCents((int)nextMin);
                break;
            case 1:
                var maxCap = Math.Max((long)q.Min.Value, Math.Min(int.MaxValue, (long)q.MutationBaselineMax.Value + 200));
                var nextMax = increase
                    ? Math.Max(q.Max.Value, Math.Min((long)q.Max.Value + 100, maxCap))
                    : Math.Max(q.Min.Value, (long)q.Max.Value - 100);
                q.Max = FixedPoint2.FromCents((int)nextMax);
                break;
            case 2:
                if (q.MutationBaselineDivisor > 0 && float.IsFinite(q.MutationBaselineDivisor))
                {
                    var step = q.MutationBaselineDivisor * .1;
                    q.PotencyDivisor = (float)Math.Clamp(q.PotencyDivisor + direction * step,
                        Math.Max(float.Epsilon, step), float.MaxValue);
                }
                break;
        }
        return q;
    }

    // Exactly 2^-48 per successful ordinary mutation event, not a 24-bit float
    // comparison whose smallest nonzero event would be far too frequent.
    public static bool RareDeletion(Func<int,int> pick) =>
        pick(65536) == 0 && pick(65536) == 0 && pick(65536) == 0;
    public static bool IsFood(string id) => id is "Nutriment" or "Vitamin" or "Protein";

    public static PlantChemQuantity ImproveFoodMinimum(PlantChemQuantity q)
    {
        if (q.Min < FixedPoint2.Zero || q.Max <= q.Min)
            return q;
        q = WithBaseline(q);
        q.Min = FixedPoint2.FromCents((int)Math.Min(q.Max.Value, (long)q.Min.Value + 100));
        return q;
    }
}
