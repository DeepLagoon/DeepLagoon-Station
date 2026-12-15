using System.Collections.Generic;
using System.Numerics;
using Robust.Shared.Prototypes;


namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent]
public sealed partial class HqCommanderSpawnProfileComponent : Component
{
    [DataField]
    public EntProtoId SquadLeaderPrototype = "PlanetaryFactionSquadLeader";

    [DataField]
    public EntProtoId SquadMemberPrototype = "PlanetaryFactionSquadMember";

    [DataField]
    public EntProtoId DefaultVehiclePrototype = "PlanetaryFactionApc";

    [DataField]
    public List<EntProtoId> VehiclePrototypes = new();

    [DataField]
    public Vector2 RallyOffset = new(2f, -2f);
}
