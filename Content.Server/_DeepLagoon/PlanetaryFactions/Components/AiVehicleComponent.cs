using System;
using System.Collections.Generic;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class AiVehicleComponent : Component
{
    [DataField] public AiVehicleKind Kind = AiVehicleKind.Apc;
    [DataField] public AiVehicleState State = AiVehicleState.Idle;
    [DataField] public EntityUid? Commander;
    [DataField] public EntityUid? HomeBase;
    [DataField] public string RouteId = string.Empty;
    [DataField] public List<EntityUid> RouteWaypoints = new();
    [DataField] public int CurrentWaypointIndex;
    [DataField] public Vector2i? TargetTile;
    [DataField] public float SafeDropoffDistance = 25f;
    [DataField] public float FireSupportDistance = 18f;
    [DataField] public List<EntityUid> AssignedSquadMembers = new();
    [DataField] public int Capacity = 8;
    [DataField] public TimeSpan UpdateInterval = TimeSpan.FromSeconds(2);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextUpdateTime;
    [DataField] public bool EvacuateOnSquadWipe = true;
}

[RegisterComponent]
public sealed partial class ConvoyWaypointComponent : Component
{
    [DataField] public string RouteId = string.Empty;
    [DataField] public int Order;
    [DataField] public string FactionId = string.Empty;
    [DataField] public bool IsRallyPoint;
}
