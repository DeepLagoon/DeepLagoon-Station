using System.Collections.Generic;
using System.Numerics;
using Robust.Shared.Prototypes;


namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent]
public sealed partial class ProceduralBaseGeneratorComponent : Component
{
    [DataField] public bool Generated;
    [DataField] public Vector2i BaseSize = new(48, 48);
    [DataField] public int MinFactionSpacing = 180;
    [DataField] public int MineBeltDepth = 8;
    [DataField] public float MineDensity = 0.06f;
    [DataField]
    public EntProtoId MinePrototype = "LandMineExplosive";
    [DataField]
    public EntProtoId WaypointPrototype = "PlanetaryConvoyWaypoint";
    [DataField] public string RoadTile = "FloorPlanetDirt";
    [DataField] public string BaseFloorTile = "FloorSteel";
    [DataField] public string CheckpointFloorTile = "FloorConcrete";
    [DataField]
    public EntProtoId WallPrototype = "WallSolid";
    [DataField]
    public EntProtoId RuinedWallPrototype = "WallSolidRust";
    [DataField]
    public EntProtoId GatePrototype = "AirlockSecurityLocked";
    [DataField]
    public EntProtoId DoorPrototype = "AirlockMaintLocked";
    [DataField]
    public List<EntProtoId> CorpsePrototypes = new() { "SalvageHumanCorpseSpawner" };
    [DataField]
    public List<EntProtoId> RuinDebrisPrototypes = new() { "SalvageSpawnerTreasure" };
    [DataField] public int OmegaCorpseClusters = 24;
    [DataField] public int OmegaCorpseClusterRadius = 4;
    [DataField] public float RuinDestructionChance = 0.35f;
    [DataField] public float RuinDebrisChance = 0.08f;
    [DataField] public List<string> FactionPool = new();
    [DataField] public int MaxFactions = 3;
    [DataField] public EntProtoId? HeadquartersPrototype = "PlanetaryFactionHeadquarters";
    [DataField] public List<EntProtoId> WorkerPrototypes = new()
    {
        "PlanetaryFactionMiner",
        "PlanetaryFactionEngineer",
    };
    [DataField] public Dictionary<string, int> StartingTargetStock = new()
    {
        ["Ore"] = 80,
        ["Steel"] = 60,
        ["Plasma"] = 30,
    };
}
