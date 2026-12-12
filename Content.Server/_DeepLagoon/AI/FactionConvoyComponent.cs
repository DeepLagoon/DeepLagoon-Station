using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.Server._DeepLagoon.AI;

/// <summary>
/// Runtime state of one physical supply convoy: the cargo truck, optional armoured escort, the
/// NPC drivers and the road path currently being followed.
/// </summary>
[RegisterComponent]
public sealed partial class FactionConvoyComponent : Component
{
    [ViewVariables]
    public string Id = string.Empty;

    [ViewVariables]
    public EntityUid OriginZone;

    [ViewVariables]
    public EntityUid DestinationZone;

    [ViewVariables]
    public EntityUid CargoVehicle;

    [ViewVariables]
    public readonly List<EntityUid> EscortVehicles = new();

    [ViewVariables]
    public readonly List<EntityUid> Drivers = new();

    [ViewVariables]
    public readonly List<Vector2> Path = new();

    [ViewVariables]
    public int PathIndex;

    [ViewVariables]
    public readonly Dictionary<string, int> Cargo = new();

    [ViewVariables]
    public Vector2 LastPosition;

    [ViewVariables]
    public TimeSpan StuckSince;

    /// <summary>While set the driver backs away from the obstacle instead of grinding into it.</summary>
    [ViewVariables]
    public TimeSpan ReverseUntil;

    /// <summary>Second failure in a row: the truck is nudged onto the route after reversing.</summary>
    [ViewVariables]
    public bool RecoveryAttempted;

    [ViewVariables]
    public bool Delivered;

    [ViewVariables]
    public TimeSpan DeleteAt;

    /// <summary>Set when the cargo vehicle was destroyed and the cargo is lost.</summary>
    [ViewVariables]
    public bool Lost;
}

/// <summary>Marks an NPC that is currently driving or crewing a faction vehicle.</summary>
[RegisterComponent]
public sealed partial class FactionDriverComponent : Component
{
    [ViewVariables]
    public EntityUid Vehicle;

    /// <summary>Convoy entity, or <see cref="EntityUid.Invalid"/> for a bus or a parked crew.</summary>
    [ViewVariables]
    public EntityUid Convoy;
}

/// <summary>
/// Runtime state of a public bus running a loop between friendly settlements.
/// </summary>
[RegisterComponent]
public sealed partial class FactionBusRouteComponent : Component
{
    [ViewVariables]
    public EntityUid HomeZone;

    [ViewVariables]
    public readonly List<Vector2> Stops = new();

    [ViewVariables]
    public readonly List<Vector2> Path = new();

    [ViewVariables]
    public int PathIndex;

    [ViewVariables]
    public int StopIndex;

    [ViewVariables]
    public Vector2 LastPosition;

    [ViewVariables]
    public TimeSpan StuckSince;

    [ViewVariables]
    public TimeSpan ReverseUntil;

    [ViewVariables]
    public bool RecoveryAttempted;

    [ViewVariables]
    public TimeSpan NextDepart;

    [ViewVariables]
    public TimeSpan NextRouteRebuild;

    [ViewVariables]
    public EntityUid? Driver;

    [ViewVariables]
    public bool Waiting;
}

/// <summary>
/// Server-only state added to a checkpoint zone: its physical barrier and per-vehicle inspection
/// bookkeeping.
/// </summary>
[RegisterComponent]
public sealed partial class FactionCheckpointRuntimeComponent : Component
{
    [ViewVariables]
    public EntityUid? Gate;

    [ViewVariables]
    public Vector2 GatePosition;

    [ViewVariables]
    public Angle GateRotation;

    /// <summary>Outward normal of the barrier, pointing away from the strongpoint.</summary>
    [ViewVariables]
    public Vector2 GateNormal = new(1f, 0f);

    [ViewVariables]
    public TimeSpan NextSetup;

    /// <summary>When the gate was opened and when it should close again.</summary>
    [ViewVariables]
    public TimeSpan GateOpenUntil;

    public readonly Dictionary<EntityUid, CheckpointVisit> Visits = new();

    public sealed class CheckpointVisit
    {
        public TimeSpan FirstSeen;
        public TimeSpan NextAction;
        public TimeSpan RefusedAt;
        public bool Inspected;
        public bool Authorized;
        public bool Punished;
        public bool CrimeRecorded;
        public float Side;
    }
}

/// <summary>One prop assembled by a faction builder, linked back to its zone so it can be rebuilt.</summary>
[RegisterComponent]
public sealed partial class FactionBuiltPropComponent : Component
{
    [ViewVariables]
    public EntityUid Zone;

    [ViewVariables]
    public string Prototype = string.Empty;

    [ViewVariables]
    public Vector2 Offset;

    [ViewVariables]
    public float Rotation;

    [ViewVariables]
    public int WoodCost;

    [ViewVariables]
    public int SteelCost;

    [ViewVariables]
    public bool Rebuild = true;
}
