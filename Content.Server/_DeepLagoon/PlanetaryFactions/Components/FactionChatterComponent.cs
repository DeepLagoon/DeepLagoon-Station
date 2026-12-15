using System;
using System.Collections.Generic;
using Content.Shared.Radio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class FactionChatterComponent : Component
{
    [DataField] public string FactionId = string.Empty;
    [DataField] public string ChatterProfile = "Default";
    [DataField] public TimeSpan MinCooldown = TimeSpan.FromSeconds(20);
    [DataField] public TimeSpan MaxCooldown = TimeSpan.FromSeconds(45);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextChatterTime;
    [DataField] public bool CanUseFactionRadio = true;
    [DataField] public ProtoId<RadioChannelPrototype> RadioChannel = "Common";
    [DataField] public float SpeakRange = 24f;
    [DataField] public List<string> FallbackLines = new();
    [DataField] public EntityUid? ConversationPartner;
}
