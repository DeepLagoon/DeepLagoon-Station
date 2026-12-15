using System;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class SquadBotComponent : Component
{
    [DataField] public EntityUid? Leader;
    [DataField] public EntityUid? BuddyUid;
    [DataField] public SquadBotState State = SquadBotState.Idle;
    [DataField] public EntityUid? AssignedTarget;
    [DataField] public bool AllowSoloFlank = false;
    [DataField] public float MaxLooseDistance = 10f;
    [DataField] public TimeSpan ReportInterval = TimeSpan.FromSeconds(3);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextReportTime;
    [DataField] public bool HoldFire;
    [DataField] public bool IsSuppressed;
    [DataField] public string LastReport = string.Empty;
}
