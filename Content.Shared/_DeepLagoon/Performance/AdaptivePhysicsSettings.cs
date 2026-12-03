using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Performance;

/// <summary>Content-owned synchronization of solver knobs that are not replicated engine CVars.</summary>
[Serializable, NetSerializable]
public sealed class AdaptivePhysicsSettings(bool enabled, int velocityIterations, int positionIterations, float sleepTime) : EntityEventArgs
{
    public readonly bool Enabled = enabled;
    public readonly int VelocityIterations = velocityIterations, PositionIterations = positionIterations;
    public readonly float SleepTime = sleepTime;
}
