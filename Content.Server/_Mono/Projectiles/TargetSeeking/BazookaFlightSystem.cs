using System.Numerics;
using Content.Server.Projectiles;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;
using PhysicsTransform = Robust.Shared.Physics.Transform;

namespace Content.Server._Mono.Projectiles.TargetSeeking;

/// <summary>Steers the R3 flight velocity towards a fixture on the locked hull.</summary>
public sealed partial class BazookaFlightSystem : EntitySystem
{
    // The previous steering applied 72 * 1.95 m/s² laterally at a cruising speed of 144 m/s.
    private const float CruiseTurnRate = 2.5f * 72f * 1.95f / 144f;
    private const float TerminalRange = 100f;
    private static readonly TimeSpan HullSampleInterval = TimeSpan.FromSeconds(0.15);

    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly HashSet<Entity<FixturesComponent>> _hullFixtures = new();

    public override void Initialize()
    {
        UpdatesAfter.Add(typeof(TargetSeekingSystem));
        UpdatesBefore.Add(typeof(ProjectileSystem));
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<BazookaFlightComponent, TargetSeekingComponent, PhysicsComponent, ProjectileComponent>();
        while (query.MoveNext(out var uid, out var flight, out var seeker, out var body, out var projectile))
        {
            // The swept collision system owns velocity while it resolves a contact.
            if (projectile.ProjectileSpent || projectile.RaycastResetVelocity != null || EntityManager.IsQueuedForDeletion(uid))
                continue;

            var xform = Transform(uid);
            var source = _transform.GetMapCoordinates(xform);
            var forward = _transform.GetWorldRotation(xform).ToWorldVec();
            var velocity = _physics.GetMapLinearVelocity(uid, body, xform);
            var parentVelocity = velocity - body.LinearVelocity;
            if (!seeker.Launched)
            {
                velocity += forward * seeker.LaunchSpeed;
                seeker.Launched = true;
            }

            if (!seeker.SeekingDisabled && seeker.CurrentTarget is { } target &&
                TryComp<PhysicsComponent>(target, out var targetBody) && TryComp<MapGridComponent>(target, out var grid) &&
                GetHullPoint(uid, flight, source, (target, grid), targetBody) is { } point)
            {
                var targetXform = Transform(target);
                var worldPoint = _transform.ToMapCoordinates(point).Position;
                var localPoint = _transform.WithEntityId(point, target).Position;
                var targetVelocity = _physics.GetMapLinearVelocity(target, targetBody, targetXform) - targetBody.LinearVelocity +
                                     _physics.GetLinearVelocity(target, localPoint, targetBody, targetXform);
                velocity = Steer(seeker, source.Position, velocity, forward, worldPoint, targetVelocity, frameTime);
                if (velocity.LengthSquared() > 0.0001f)
                    _transform.SetWorldRotation(xform, velocity.ToWorldAngle());
            }
            else
            {
                velocity += forward * (seeker.Acceleration * frameTime);
            }

            var speed = velocity.Length();
            if (speed > seeker.MaxSpeed)
                velocity *= seeker.MaxSpeed / speed;

            _physics.SetLinearVelocity(uid, velocity - parentVelocity, body: body);
        }
    }

    private static Vector2 Steer(TargetSeekingComponent seeker, Vector2 origin, Vector2 velocity, Vector2 forward,
        Vector2 hull, Vector2 targetVelocity, float frameTime)
    {
        var offset = hull - origin;
        var distance = offset.Length();
        if (distance <= 0.001f)
            return velocity;

        var terminal = distance < TerminalRange;
        var proximity = Math.Clamp(1f - distance / TerminalRange, 0f, 1f);
        var frameVelocity = terminal ? targetVelocity : Vector2.Zero;
        var relativeVelocity = velocity - frameVelocity;
        var speed = relativeVelocity.Length();
        var wanted = offset;
        if (!terminal && MechBallisticsSystem.TryIntercept(origin, Vector2.Zero, hull, targetVelocity,
                Math.Clamp(speed, seeker.MaxSpeed * 0.5f, seeker.MaxSpeed), seeker.PredictionTimeLimit ?? 4f, null, out var intercept))
            wanted = intercept - origin;

        var heading = speed > 0.01f ? relativeVelocity.ToAngle() : forward.ToAngle();
        var error = Angle.ShortestDistance(heading, wanted.ToAngle()).Theta;
        var rate = Math.Min(seeker.TurnRate?.Theta ?? double.PositiveInfinity, CruiseTurnRate * (1f + 3f * proximity));
        var delta = Math.Clamp(error, -rate * frameTime, rate * frameTime);
        var direction = (heading + delta).ToVec();

        // In the hull's reference frame the terminal pass points directly into the fixture. Brake on a missed pass.
        var along = Vector2.Dot(frameVelocity, direction);
        var speedLimit = MathF.Max(0f, MathF.Sqrt(MathF.Max(0f, seeker.MaxSpeed * seeker.MaxSpeed -
            frameVelocity.LengthSquared() + along * along)) - along);
        if (terminal)
        {
            speedLimit = MathF.Min(speedLimit, MathF.Max(12f, distance * 6f));
            if (Math.Abs(error) > Math.PI / 3)
                speedLimit = MathF.Min(speedLimit, seeker.MaxSpeed * 0.3f);
        }

        var speedChange = seeker.Acceleration * frameTime;
        speed += Math.Clamp(speedLimit - speed, -4f * speedChange, speedChange);
        return direction * speed + frameVelocity;
    }

    private EntityCoordinates? GetHullPoint(EntityUid missile, BazookaFlightComponent flight, MapCoordinates source,
        Entity<MapGridComponent> target, PhysicsComponent targetBody)
    {
        if (flight.SampledTarget != target.Owner)
        {
            flight.SampledTarget = target;
            flight.HullPoint = null;
            flight.NextHullSample = default;
        }

        if (_timing.CurTime < flight.NextHullSample && (flight.HullPoint is not { } cached ||
            !TerminatingOrDeleted(cached.EntityId) && IsOnHull(cached.EntityId, target)))
            return flight.HullPoint;

        flight.NextHullSample = _timing.CurTime + HullSampleInterval;
        flight.HullPoint = null;
        if (!TryComp<FixturesComponent>(missile, out var fixtures) ||
            !fixtures.Fixtures.TryGetValue(SharedProjectileSystem.ProjectileFixture, out var projectileFixture))
            return null;

        var mask = projectileFixture.CollisionMask;
        var center = _transform.ToMapCoordinates(new EntityCoordinates(target, targetBody.LocalCenter)).Position;
        var offset = center - source.Position;
        var distanceSquared = float.PositiveInfinity;
        if (offset.LengthSquared() > 0.0001f)
        {
            var ray = new CollisionRay(source.Position, Vector2.Normalize(offset), mask);
            foreach (var hit in _physics.IntersectRayWithPredicate(source.MapId, ray, target.Owner,
                         (entity, owner) => !IsOnHull(entity, owner), offset.Length() + target.Comp.LocalAABB.Size.Length()))
                Consider(hit.HitEntity);
        }

        if (flight.HullPoint != null)
            return flight.HullPoint;

        // A ray through open framing can miss every wall. Fall back to collidable structures on this grid only.
        _hullFixtures.Clear();
        _lookup.GetLocalEntitiesIntersecting(target, target.Comp.LocalAABB, _hullFixtures, LookupFlags.Static);
        foreach (var entity in _hullFixtures)
        {
            if (IsOnHull(entity, target))
                Consider(entity);
        }
        _hullFixtures.Clear();
        return flight.HullPoint;

        void Consider(EntityUid entity)
        {
            if (!TryComp<FixturesComponent>(entity, out var holder))
                return;

            var matrix = _transform.GetWorldMatrix(entity);
            foreach (var fixture in holder.Fixtures.Values)
            {
                if (!fixture.Hard || (fixture.CollisionLayer & mask) == 0)
                    continue;

                var shape = fixture.Shape;
                for (var child = 0; child < shape.ChildCount; child++)
                {
                    var local = shape is PolygonShape polygon ? polygon.Centroid : shape.ComputeAABB(PhysicsTransform.Empty, child).Center;
                    var candidate = Vector2.Transform(local, matrix);
                    var candidateDistance = Vector2.DistanceSquared(candidate, source.Position);
                    if (candidateDistance >= distanceSquared)
                        continue;

                    distanceSquared = candidateDistance;
                    flight.HullPoint = new EntityCoordinates(entity, local);
                }
            }
        }
    }

    private bool IsOnHull(EntityUid entity, EntityUid grid) => entity == grid ||
        TryComp<TransformComponent>(entity, out var xform) && xform.Anchored && xform.GridUid == grid;
}
