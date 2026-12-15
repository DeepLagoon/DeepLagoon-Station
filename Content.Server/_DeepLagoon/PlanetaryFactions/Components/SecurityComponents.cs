using System;
using System.Collections.Generic;
using Content.Shared.Radio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class BaseAntiAirComponent : Component
{
    [DataField] public float ScanRadius = 220f;
    [DataField] public TimeSpan ScanInterval = TimeSpan.FromSeconds(3);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextScanTime;
    [DataField] public TimeSpan WarningDelay = TimeSpan.FromSeconds(12);
    [DataField] public EntityUid? WarnedTarget;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan FireAllowedTime;
    [DataField]
    public EntProtoId ProjectilePrototype = "BulletRocket";
    [DataField]
    public EntProtoId TurretGunPrototype = "PlanetaryFactionAAGun";
    [DataField] public bool Disabled;
    [DataField] public EntityUid? PowerSource;
}

[RegisterComponent]
public sealed partial class CheckpointZoneComponent : Component
{
    [DataField] public string FactionId = string.Empty;
    [DataField] public bool StrictSearch = true;
    [DataField] public bool AllowUnarmedVisitors = true;
    [DataField]
    public EntProtoId GuestPassPrototype = "PlanetaryFactionGuestPass";
    [DataField] public List<EntityUid> ControlledDoors = new();
    [DataField] public HashSet<string> ContrabandTags = new() { "Contraband", "Syndicate" };
    [DataField] public LocId DenyMessage = "checkpoint-access-denied";
    [DataField] public float InspectionRadius = 2.5f;
    [DataField] public TimeSpan GuestPassDuration = TimeSpan.FromMinutes(10);
}

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class GuestPassComponent : Component
{
    [DataField] public string IssuerFaction = string.Empty;
    [DataField] public EntityUid? IssuedTo;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan ExpiresAt;
    [DataField] public bool Revoked;
}

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class RadioOperatorComponent : Component
{
    [DataField] public EntityUid? Headquarters;
    [DataField] public TimeSpan CallInDuration = TimeSpan.FromSeconds(6);
    [DataField] public bool IsCalling;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan CallCompleteTime;
    [DataField] public EntityUid? ThreatTarget;
    [DataField] public float AlertRadius = 30f;
    [DataField] public TimeSpan Cooldown = TimeSpan.FromSeconds(45);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextAllowedCallTime;
}

[RegisterComponent]
public sealed partial class FactionPropertyComponent : Component
{
    [DataField] public string FactionId = string.Empty;
    [DataField] public int Value = 1;
    [DataField] public bool TriggerTheftAlert = true;
    [DataField] public bool TheftReported;
}
