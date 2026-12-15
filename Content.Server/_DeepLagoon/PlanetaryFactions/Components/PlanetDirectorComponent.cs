using System;
using System.Collections.Generic;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class PlanetDirectorComponent : Component
{
    [DataField] public PlanetThreatLevel ThreatLevel = PlanetThreatLevel.Peaceful1;
    [DataField] public bool IsManhuntActive;
    [DataField] public TimeSpan ScanInterval = TimeSpan.FromSeconds(15);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextScanTime;
    [DataField] public List<EntityUid> Factions = new();
    [DataField] public Dictionary<string, float> TensionMatrix = new();
    [DataField] public Dictionary<string, FactionRelationState> RelationMatrix = new();
    [DataField] public float SkirmishTensionThreshold = 45f;
    [DataField] public float WarTensionThreshold = 70f;
    [DataField] public float TotalWarTensionThreshold = 90f;
    [DataField] public float PlayerInterestRadius = 150f;
    [ViewVariables] public List<EntityUid> KnownPlayers = new();
}
