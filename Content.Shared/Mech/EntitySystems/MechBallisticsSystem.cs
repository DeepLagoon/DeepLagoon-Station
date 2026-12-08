using System.Numerics;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Spawners;

namespace Content.Shared.Mech.EntitySystems;

public sealed partial class MechBallisticsSystem : EntitySystem
{
    public const float AssistRadius = 8f;

    [Dependency] private SharedGunSystem _guns = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public Vector2 GetContactPosition(EntityUid contact, PhysicsComponent body) =>
        _transform.ToMapCoordinates(new EntityCoordinates(contact, body.LocalCenter)).Position;

    public bool TryGetAim(EntityUid mech, Entity<GunComponent> gun, Vector2 target, Vector2 targetVelocity, out Vector2 aim)
    {
        aim = default;
        if (!TryComp<MechEquipmentComponent>(gun, out var equipment) || !equipment.BallisticLead ||
            !_guns.TryNextShootPrototype((gun.Owner, gun.Comp), out var ammo))
            return false;

        var projectile = _guns.GetBulletPrototype(ammo);
        if (!projectile.TryComp<TimedDespawnComponent>(out var despawn, EntityManager.ComponentFactory))
            return false;

        // Mech shots start at the user's transform and inherit the gun's map velocity.
        var origin = _transform.GetWorldPosition(mech);
        var inherited = _physics.GetMapLinearVelocity(gun.Owner);
        return TryIntercept(origin, inherited, target, targetVelocity, gun.Comp.ProjectileSpeedModified,
            despawn.Lifetime, equipment.ProjectileRange, out aim);
    }

    public static bool TryIntercept(Vector2 origin, Vector2 inherited, Vector2 target, Vector2 targetVelocity,
        float projectileSpeed, float lifetime, float? range, out Vector2 aim)
    {
        aim = default;
        var offset = target - origin;
        var relative = targetVelocity - inherited;
        var c = (double) offset.LengthSquared();
        if (projectileSpeed <= 0f || c <= 0.0001)
            return false;

        // Solve |offset + relative * t| = projectileSpeed * t, taking the first positive root.
        var a = (double) relative.LengthSquared() - (double) projectileSpeed * projectileSpeed;
        var b = 2d * Vector2.Dot(offset, relative);
        var discriminant = b * b - 4d * a * c;
        if (discriminant < 0d)
            return false;

        var root = Math.Sqrt(discriminant);
        var q = -0.5d * (b + Math.CopySign(root, b));
        var first = q / a;
        var second = c / q;
        var time = double.IsFinite(first) && first > 0d ? first : double.PositiveInfinity;
        if (second > 0d)
            time = Math.Min(time, second);

        var seconds = (float) time;
        if (!float.IsFinite(seconds) || seconds <= 0f)
            return false;

        // A fixed range replaces the projectile's lifetime with range / actual launch speed.
        if (range is { } maxRange
                ? (offset + targetVelocity * seconds).LengthSquared() > maxRange * maxRange
                : seconds > lifetime)
            return false;

        aim = target + relative * seconds;
        return float.IsFinite(aim.X) && float.IsFinite(aim.Y);
    }
}
