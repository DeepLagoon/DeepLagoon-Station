using System;
using System.Collections.Generic;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class SquadLeaderComponent : Component
{
    [DataField] public EntityUid? Commander;
    [DataField] public SquadOrderType Order = SquadOrderType.Idle;
    [DataField] public EntityUid? ObjectiveEntity;
    [DataField] public Vector2i? ObjectiveTile;
    [DataField] public List<EntityUid> Members = new();
    [DataField] public float MaxCoherencyRadius = 14f;
    [DataField] public bool HoldFire;
    [DataField] public bool AmbushArmed;
    [DataField] public Vector2i? AmbushCenter;
    [DataField] public float AmbushTriggerRadius = 6f;
    [DataField] public TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextUpdateTime;
    [DataField] public Vector2i? LastKnownEnemyTile;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan LastContactTime;
    [DataField] public bool AllowSuccession = true;
}
