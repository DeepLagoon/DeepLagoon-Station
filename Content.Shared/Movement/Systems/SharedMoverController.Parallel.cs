using System.Numerics;
using Content.Shared.Maps;
using Content.Shared.Movement.Components;
using Robust.Shared.Physics.Components;

namespace Content.Shared.Movement.Systems;

public abstract partial class SharedMoverController
{
    protected readonly record struct MobMovementStep(EntityUid Uid, InputMoverComponent Mover,
        PhysicsComponent Physics, TransformComponent Transform, ContentTileDefinition? Tile,
        EntityUid? RelaySource, bool Weightless, Vector2 WishDir, Vector2 Velocity,
        float MinimumFrictionSpeed, float FrameTime, float Friction, float Acceleration, bool CanAccelerate,
        float PrecisionTileSize, Angle GridRotation)
    {
        public Vector2 Calculate()
        {
            var velocity = MovementVelocityMath.Calculate(Velocity, WishDir, MinimumFrictionSpeed,
                FrameTime, Friction, Acceleration, CanAccelerate);
            return PrecisionTileSize > 0f
                ? LimitPrecisionMovement(Transform.LocalPosition, velocity, GridRotation, PrecisionTileSize, FrameTime)
                : velocity;
        }
    }
}

/// <summary>Pure locomotion arithmetic, shared by sequential and parallel server movement.</summary>
public static class MovementVelocityMath
{
    public static Vector2 BrakeOnRelease(Vector2 velocity, Vector2 direction, float speed, float friction, float frameTime)
    {
        // Поперечный толчок и скорость сверх собственного бега остаются у физики.
        var forward = MathF.Min(Vector2.Dot(velocity, direction), speed);
        if (forward <= 0f || friction <= 0f || frameTime <= 0f)
            return velocity;

        // После первого шага трение оставит путь v * (1/f - dt). Цель при беге около 4 см.
        const float coast = 0.009f;
        var remaining = 1f / friction - frameTime;
        return remaining <= coast ? velocity : velocity - direction * (forward * (1f - coast / remaining));
    }

    public static Vector2 Calculate(Vector2 velocity, Vector2 wishDir, float minimumFrictionSpeed,
        float frameTime, float friction, float acceleration, bool canAccelerate)
    {
        if (velocity.Length() >= minimumFrictionSpeed)
            velocity *= Math.Clamp(1f - frameTime * friction, 0f, 1f);
        if (canAccelerate)
            SharedMoverController.Accelerate(ref velocity, in wishDir, acceleration, frameTime);
        return velocity;
    }
}
