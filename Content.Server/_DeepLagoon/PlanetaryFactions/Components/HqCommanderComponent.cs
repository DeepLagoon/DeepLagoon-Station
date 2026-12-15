using System;
using System.Collections.Generic;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class HqCommanderComponent : Component
{
    [DataField] public EntityUid? CurrentObjective;
    [DataField] public SquadOrderType CurrentOrder = SquadOrderType.Idle;
    [DataField] public TimeSpan DecisionInterval = TimeSpan.FromSeconds(10);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextDecisionTime;
    [DataField] public int MaxActiveSquads = 3;
    [DataField] public List<EntityUid> ActiveSquads = new();
    [DataField] public List<EntityUid> OwnedVehicles = new();
    [ViewVariables] public Queue<EntityUid> ReinforcementRequests = new();
    [DataField] public float DefenseRadius = 120f;
    [DataField] public int MinSquadSize = 4;
    [DataField] public int MaxSquadSize = 8;
    [DataField] public int MaxActiveVehicles = 2;
}
