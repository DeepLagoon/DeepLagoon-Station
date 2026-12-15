using System;
using System.Collections.Generic;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class BaseConstructionManagerComponent : Component
{
    [DataField] public List<EntityUid> BuildQueue = new();
    [DataField] public TimeSpan ProcessInterval = TimeSpan.FromSeconds(10);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextProcessTime;
    [DataField] public int MaxActiveScaffolds = 4;
    [DataField] public float BaseRadius = 80f;
}
