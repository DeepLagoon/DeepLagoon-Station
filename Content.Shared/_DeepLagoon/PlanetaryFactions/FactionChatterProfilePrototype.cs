using System.Collections.Generic;
using Robust.Shared.Prototypes;

namespace Content.Shared._DeepLagoon.PlanetaryFactions;

[Prototype("factionChatterProfile")]
public sealed partial class FactionChatterProfilePrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField]
    public List<LocId> PatrolLines = new();

    [DataField]
    public List<LocId> CombatLines = new();

    [DataField]
    public List<LocId> RetreatLines = new();

    [DataField]
    public List<LocId> RadioReports = new();

    [DataField]
    public List<LocId> AlertLines = new();
}
