using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent]
public sealed partial class PlanetFactionComponent : Component
{
    [DataField(required: true)]
    public ProtoId<PlanetaryFactionPrototype> FactionId = string.Empty;

    [DataField] public EntityUid? Headquarters;
    [DataField] public string Callsign = string.Empty;
}
