using System.Collections.Generic;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.Shared._DeepLagoon.PlanetaryFactions;

[Prototype("planetaryFaction")]
public sealed partial class PlanetaryFactionPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name = string.Empty;

    [DataField]
    public Color Color = Color.White;

    [DataField]
    public List<EntProtoId> DefaultGear = new();

    [DataField]
    public Dictionary<string, List<EntProtoId>> CounterGear = new();

    [DataField]
    public List<EntProtoId> CivilianRoles = new();

    [DataField]
    public List<EntProtoId> SoldierRoles = new();

    [DataField]
    public List<EntProtoId> VehicleRoles = new();
}
