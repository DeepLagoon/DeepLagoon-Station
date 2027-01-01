using System.Linq;
using System.Collections.Frozen;
using System.Collections.Immutable;
using Content.Shared.Botany.Selector.Map;
namespace Content.Shared.Botany.Selector.Effects;

public enum EffectTarget {
    Yield, Potency, MaturationCycles, HarvestInterval, Lifespan,
    ExistingOtherSubstances, ExistingFoodSubstances, ExistingSubstances,
    WaterPerCycle, FeedPerCycle, ToxinTolerance, FreshnessMinutes, SeedsPerHarvest,
    RandomCompositionChange, SingleHarvest, GrowthWithoutWater, WaterStarvationDamage,
    HealthRecoveryRate, TemperatureToleranceSpanK, AgingAfterHarvest
}
public enum EffectOp { Add, Multiply, Set, HarvestLinear, ScaleDominantGroup, ScaleSmallerGroup }
public enum Condition { Always, PotencyAbove75, RoundedYieldAtMost3, WaitedThreeCyclesAfterRipening, NoWater, ModerateToxins }

/// <summary>HarvestLinear: multiplier = Value + Secondary * effective prior harvest count (smoothly diminishing after four prior harvests).
/// Group selectors are atomic; Value is chosen group's multiplier, Secondary is the other group's.
/// NeedsGameplayHook means V5.1 only displayed the condition/effect; no working simulation implied.</summary>
public readonly record struct EffectTerm(EffectTarget Target, EffectOp Operation, decimal Value,
    Condition When, decimal Secondary, bool NeedsGameplayHook = false)
{
    // Forwarding overload keeps the exact decimal default without DecimalConstantAttribute.
    public EffectTerm(EffectTarget target, EffectOp operation, decimal value,
        Condition when = Condition.Always, bool needsGameplayHook = false)
        : this(target, operation, value, when, 0m, needsGameplayHook) { }
}

public sealed record EffectDefinition(string Id, NodeKind Kind, int EvaluationOrder, IReadOnlyList<EffectTerm> Terms)
{
    public string NameLocId => $"plant-selector-effect-{Id}-name";
    public string DescriptionLocId => $"plant-selector-effect-{Id}-description";
}

public static partial class EffectCatalog {
    private static EffectDefinition Define(string id, NodeKind kind, int order, params EffectTerm[] terms) =>
        new(id, kind, order, ImmutableArray.CreateRange(terms));
    public static IReadOnlyList<EffectDefinition> All { get; } = ImmutableArray.CreateRange(Build());
    public static FrozenDictionary<string, EffectDefinition> ById { get; } =
        All.ToFrozenDictionary(d => d.Id, StringComparer.Ordinal);
    public static IReadOnlyList<GenomeProperty> GeneratorProperties { get; } =
        ImmutableArray.CreateRange(All.Where(d => d.Kind != NodeKind.Unique).Select(d => new GenomeProperty(d.Id, d.Kind)));
    // Explicit future server configuration may attach only approved properties from this list.
    public static IReadOnlyList<GenomeProperty> UniqueProperties { get; } =
        ImmutableArray.CreateRange(All.Where(d => d.Kind == NodeKind.Unique).Select(d => new GenomeProperty(d.Id, d.Kind)));
}
