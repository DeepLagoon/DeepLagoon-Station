using System;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Derived effects on existing native tick recovery, dormancy and temperature checks.
/// No genetic fields, no new atmospheric simulation, and no global HP modifier.</summary>
public static class SelectorEnvironmentRules
{
    public const float WaterStarvationThreshold = 10f;

    public static bool SupportsSleep(string id, EffectTerm term) =>
        id == "sleep" && term.NeedsGameplayHook && term.When == Condition.NoWater &&
        term.Operation == EffectOp.Set && term.Value == 0m && term.Secondary == 0m &&
        term.Target is EffectTarget.GrowthWithoutWater or EffectTarget.WaterStarvationDamage;

    public static bool IsSleepEffect(EffectDefinition definition) =>
        definition.Id == "sleep" && definition.Terms.Count == 2 &&
        SupportsSleep(definition.Id, definition.Terms[0]) && SupportsSleep(definition.Id, definition.Terms[1]) &&
        definition.Terms[0].Target != definition.Terms[1].Target;

    public static bool IsNumericNativeTerm(string id, EffectTerm term) =>
        term.NeedsGameplayHook && term.When == Condition.Always &&
        (id == "heal" && term.Target == EffectTarget.HealthRecoveryRate &&
         term.Operation == EffectOp.Multiply && term.Value == 2m ||
         id == "temp" && term.Target == EffectTarget.TemperatureToleranceSpanK &&
         term.Operation == EffectOp.Add && term.Value == 15m);

    public static decimal? ReadNativeTemperatureRange(float min, float max)
    {
        if (!float.IsFinite(min) || !float.IsFinite(max) || min < 0f || max < min ||
            (double)max >= (double)decimal.MaxValue)
            return null;
        return (decimal)max - (decimal)min;
    }

    /// <summary>Scale only an existing positive natural recovery roll. The caller
    /// keeps native probability and health/endurance clamp, including zero and damage.</summary>
    public static float ScaleNaturalRecovery(float rolled, float? multiplier)
    {
        if (rolled <= 0f || !float.IsFinite(rolled) || multiplier is not { } m ||
            !float.IsFinite(m) || m < 1f)
            return rolled;
        var scaled = rolled * m;
        return float.IsFinite(scaled) ? scaled : rolled;
    }

    /// <summary>Expand total width, not each edge. At absolute zero transfer
    /// the unused cold-side expansion to the high threshold. Never mutate the gene.</summary>
    public static (float Min, float Max) ExpandTemperatureRange(float min, float max, float? bonus)
    {
        if (ReadNativeTemperatureRange(min, max) == null || bonus is not { } b ||
            !float.IsFinite(b) || b <= 0f)
            return (min, max);
        var cold = MathF.Min(min, b / 2f);
        var high = max + (b - cold);
        return float.IsFinite(high) ? (min - cold, high) : (min, max);
    }
}
