using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.PlanetaryFactions;

[Serializable, NetSerializable]
public enum PlanetThreatLevel : byte
{
    Peaceful1 = 1,
    Peaceful2 = 2,
    Frontier3 = 3,
    Frontier4 = 4,
    Frontier5 = 5,
    WarZone6 = 6,
    WarZone7 = 7,
    WarZone8 = 8,
    BlackSite9 = 9,
    Omega10 = 10,
}

[Serializable, NetSerializable]
public enum BuildingType : byte
{
    Headquarters,
    Warehouse,
    Barracks,
    PowerPlant,
    Medbay,
    Garage,
    RuinedBlock,
}

[Serializable, NetSerializable]
public enum PerimeterSide : byte
{
    North,
    South,
    East,
    West,
}

[Serializable, NetSerializable]
public enum ConstructionPhase : byte
{
    Blueprint = 0,
    Scaffold = 1,
    Completed = 2,
    Damaged = 3,
}

[Serializable, NetSerializable]
public enum CivilianRole : byte
{
    Miner,
    Engineer,
    Merchant,
    Medic,
}

[Serializable, NetSerializable]
public enum AiVehicleState : byte
{
    Idle,
    MovingToRally,
    MovingToDropoff,
    DeployingTroops,
    FireSupport,
    ReturningToBase,
    Evacuating,
    Disabled,
}

[Serializable, NetSerializable]
public enum AiVehicleKind : byte
{
    Apc,
    CargoConvoy,
    Dropship,
}

[Serializable, NetSerializable]
public enum SquadOrderType : byte
{
    Idle,
    Move,
    Assault,
    Defend,
    Ambush,
    Retreat,
    Escort,
    SearchAndDestroy,
}

[Serializable, NetSerializable]
public enum SquadBotState : byte
{
    Idle,
    FollowLeader,
    HoldPosition,
    Attack,
    Reloading,
    TakingCover,
    Suppressing,
    Retreating,
}

[Serializable, NetSerializable]
public enum FactionRelationState : byte
{
    Neutral,
    Tense,
    BorderSkirmish,
    War,
    TotalWar,
}

[Serializable, NetSerializable]
public enum ThreatCounterType : byte
{
    LongRange,
    CloseRange,
    Stealth,
    HeavyArmor,
}
