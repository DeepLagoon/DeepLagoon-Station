using System;
using System.Collections.Generic;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ConstructionPhaseComponent : Component
{
    [DataField] public ConstructionPhase Phase = ConstructionPhase.Blueprint;
    [DataField]
    public EntProtoId? TargetPrototype;
    [DataField]
    public EntProtoId? ScaffoldPrototype;
    [DataField] public Dictionary<string, int> RequiredResources = new();
    [DataField] public Dictionary<string, int> DeliveredResources = new();
    [DataField] public float BuildWorkRequired = 10f;
    [DataField] public float BuildWorkProgress;
    [DataField] public bool AutoRepairEnabled = true;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextTick;
}

[RegisterComponent]
public sealed partial class ConstructionScaffoldComponent : Component
{
    [DataField] public EntityUid? OwnerConstruction;
    [DataField] public float Integrity = 100f;
}

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class CivilianWorkerComponent : Component
{
    [DataField(required: true)] public CivilianRole Role = CivilianRole.Miner;
    [DataField] public EntityUid? HomeBase;
    [DataField] public TimeSpan WorkInterval = TimeSpan.FromSeconds(20);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextWorkTime;
    [DataField] public EntityUid? CurrentTaskTarget;
    [DataField] public bool SimulationEnabled = true;
}
