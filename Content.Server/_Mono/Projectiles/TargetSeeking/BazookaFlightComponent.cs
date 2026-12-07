using Robust.Shared.Map;

namespace Content.Server._Mono.Projectiles.TargetSeeking;

[RegisterComponent]
public sealed partial class BazookaFlightComponent : Component
{
    public EntityUid? SampledTarget;
    public EntityCoordinates? HullPoint;
    public TimeSpan NextHullSample;
}
