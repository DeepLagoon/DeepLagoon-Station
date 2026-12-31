using Robust.Shared.Prototypes;

namespace Content.Shared.Research.Prototypes;

/// <summary>An optional alternate funding path for an existing technology.
/// Samples never mint general-purpose research points.</summary>
[Prototype]
public sealed partial class BotanicalResearchProjectPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public ProtoId<TechnologyPrototype> Technology;

    [DataField(required: true)]
    public HashSet<EntProtoId> Species = new();

    [DataField(required: true)]
    public int SamplesRequired;

    [DataField(required: true)]
    public int ReducedCost;
}
