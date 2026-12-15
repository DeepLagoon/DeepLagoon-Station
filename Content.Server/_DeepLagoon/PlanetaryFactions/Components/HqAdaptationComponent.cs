using System;
using System.Collections.Generic;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class HqAdaptationComponent : Component
{
    [DataField] public float LongRangeThreatScore;
    [DataField] public float CloseRangeThreatScore;
    [DataField] public float StealthThreatScore;
    [DataField] public float HeavyArmorThreatScore;
    [DataField] public TimeSpan DecayInterval = TimeSpan.FromMinutes(10);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextDecayTime;
    [DataField] public float DecayFactor = 0.75f;
    [DataField] public float ActivationThreshold = 2.0f;
    [DataField] public string ActiveDoctrineSuffix = string.Empty;
    [DataField] public List<string> RecentIncidentLog = new();
    [DataField] public int MaxIncidentLogEntries = 20;
    [DataField] public Dictionary<ThreatCounterType, float> DoctrineThresholds = new()
    {
        { ThreatCounterType.LongRange, 3f },
        { ThreatCounterType.CloseRange, 3f },
        { ThreatCounterType.Stealth, 2f },
        { ThreatCounterType.HeavyArmor, 2f },
    };
}
