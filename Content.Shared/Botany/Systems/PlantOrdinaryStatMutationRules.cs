using System;

namespace Content.Shared.Botany.Systems;

public enum OrdinaryPlantStat : byte
{
    Endurance, Yield, Lifespan, Maturation, Production, Potency,
}

/// <summary>One independent ordinary mutation. A positive draw always means a benefit,
/// not necessarily an increasing field. Existing exceptional genetics are never snapped
/// to a bound; a mutation may move inward but cannot grow that exception further.</summary>
public static class PlantOrdinaryStatMutationRules
{
    public static float Delta(OrdinaryPlantStat stat, float current, float innate, float step,
        float roll, float roundingRoll)
    {
        if (!float.IsFinite(current) || !float.IsFinite(innate) || !float.IsFinite(step) || step <= 0f ||
            !float.IsFinite(roll) || roll is < 0f or > 1f ||
            !float.IsFinite(roundingRoll) || roundingRoll is < 0f or >= 1f)
            return 0f;

        var integer = stat is OrdinaryPlantStat.Endurance or OrdinaryPlantStat.Yield or OrdinaryPlantStat.Lifespan;
        var smallerIsBetter = stat is OrdinaryPlantStat.Maturation or OrdinaryPlantStat.Production;
        var absoluteMin = stat is OrdinaryPlantStat.Maturation or OrdinaryPlantStat.Production or OrdinaryPlantStat.Endurance ? 1f : 0f;
        // The previous ApplyRange was a directional bias, not a clamp. Preserve its
        // previous attainable HP/lifespan envelope (one step past the old thresholds),
        // and use the established ordinary transferable yield/potency/production limits.
        // Authored slow plants need genuine room for a harmful roll as well.
        var (lower, upper) = stat switch
        {
            OrdinaryPlantStat.Endurance => (MathF.Max(1f, 50f - step), 150f + step),
            OrdinaryPlantStat.Yield => (0f, 6f),
            OrdinaryPlantStat.Lifespan => (MathF.Max(0f, 10f - step), 80f + step),
            OrdinaryPlantStat.Maturation => (3f, MathF.Max(8f + step, innate + 1.5f * step)),
            OrdinaryPlantStat.Production => (3f, MathF.Max(10f + step, innate + 1.5f * step)),
            OrdinaryPlantStat.Potency => (0f, 50f),
            _ => (float.NaN, float.NaN),
        };
        if (!float.IsFinite(lower) || !float.IsFinite(upper))
            return 0f;

        // Preserve innate exceptions (e.g. production=1) and already-present
        // extreme genes without granting a new outward ratchet. Absolute safety
        // floors still apply to all valid genes.
        lower = MathF.Max(absoluteMin, MathF.Min(lower, MathF.Min(innate, current)));
        upper = MathF.Max(upper, MathF.Max(innate, current));
        if (lower > upper || current < absoluteMin)
            return 0f;

        var delta = (2.5f * roll - 1.5f) * step * (smallerIsBetter ? -1f : 1f);
        if (!float.IsFinite(delta))
            return 0f;
        if (integer)
        {
            // Truncation would turn almost every beneficial yield roll into zero.
            // Unbiased stochastic rounding preserves the continuous expected value.
            var floor = MathF.Floor(delta);
            delta = floor + (roundingRoll < delta - floor ? 1f : 0f);
            // Preserve integer deltas even if a legacy raw HP/lifespan is fractional.
            var lowDelta = MathF.Ceiling(lower - current);
            var highDelta = MathF.Floor(upper - current);
            if (lowDelta > highDelta)
                return 0f;
            delta = Math.Clamp(delta, lowDelta, highDelta);
            return delta < int.MinValue || (double)delta > int.MaxValue ? 0f : delta;
        }
        return Math.Clamp(delta, lower - current, upper - current);
    }
}
