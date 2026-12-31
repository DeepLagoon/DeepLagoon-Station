using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.Botany.Components;

[Serializable, NetSerializable]
public enum PlantExperimentKind
{
    Hyperzine, Blood, Toxin, Recovery, Nothing, Cross, Pests, Cold, Vacuum, Fire
}

/// <summary>One opt-in species experiment. Ordinary mutagen and paid selector
/// transitions use their existing species edges independently.</summary>
[Prototype]
public sealed partial class PlantExperimentRulePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public EntProtoId Source;
    [DataField(required: true)] public EntProtoId Target;
    [DataField(required: true)] public PlantExperimentKind Kind;
    [DataField] public float Threshold;
    [DataField] public float SecondaryThreshold;
    [DataField] public float DurationSeconds;
    [DataField] public int Quantity;
    [DataField] public EntProtoId? Pollen;
}
