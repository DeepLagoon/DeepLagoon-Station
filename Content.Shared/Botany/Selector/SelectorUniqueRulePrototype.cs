using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Selector.Map;

/// <summary>Server-only opt-in per species/property. Positive integer hundredths avoid float rounding.</summary>
[Prototype]
public sealed partial class SelectorUniqueRulePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public string Species = default!;
    [DataField(required: true)] public string Property = default!;
    [DataField(required: true)] public Dictionary<string, int> CostCents = new(StringComparer.Ordinal);
}
