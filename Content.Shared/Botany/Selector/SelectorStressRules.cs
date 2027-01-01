using System;

namespace Content.Shared.Botany.Selector.Effects;

/// <summary>Stress applies only to actual fruit chemistry at a known harvest-batch condition.</summary>
public static class SelectorStressRules
{
    public static bool Supports(string id, EffectTerm term) => id == "stress" &&
        term.Target == EffectTarget.ExistingSubstances && term.Operation == EffectOp.Multiply &&
        term.Value == 1.35m && term.When == Condition.ModerateToxins && term.Secondary == 0m && term.NeedsGameplayHook;

    /// <summary>Use the native effective tolerance: positive toxins without toxin damage.
    /// A missing/invalid observation is unknown, not an invented zero or a bonus.</summary>
    public static bool? IsModerate(float? toxinLevel, float? effectiveTolerance)
    {
        if (toxinLevel is not { } level || effectiveTolerance is not { } tolerance ||
            !float.IsFinite(level) || !float.IsFinite(tolerance) || level < 0f || tolerance < 0f)
            return null;
        return level > 0f && level <= tolerance;
    }
}
