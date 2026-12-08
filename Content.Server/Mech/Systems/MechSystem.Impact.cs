using System.Numerics;
using Content.Shared.Damage;
using Content.Shared.Mech.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Server.Mech.Systems;

public sealed partial class MechSystem
{
    [Dependency] private SharedPhysicsSystem _impactPhysics = default!;
    [Dependency] private SharedTransformSystem _impactTransform = default!;

    private readonly Dictionary<(EntityUid Mech, EntityUid Other), float> _mechImpacts = new();

    private void InitializeImpacts()
    {
        SubscribeLocalEvent<MechSpaceFlightComponent, StartCollideEvent>(OnMechImpact);
        SubscribeLocalEvent<MechSpaceFlightComponent, EndCollideEvent>(OnMechImpactEnd);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        foreach (var (pair, amount) in _mechImpacts)
        {
            if (TryComp<MechComponent>(pair.Mech, out var mech) && !mech.Broken)
                _damageable.TryChangeDamage(pair.Mech, new DamageSpecifier { DamageDict = { ["Blunt"] = amount } });
        }

        _mechImpacts.Clear();
        UpdateCargoMagnets(frameTime);
    }

    private void OnMechImpact(EntityUid uid, MechSpaceFlightComponent flight, ref StartCollideEvent args)
    {
        if (!args.OurFixture.Hard || !args.OtherFixture.Hard || args.PointCount == 0 ||
            !TryComp<MechComponent>(uid, out var mech) || mech.Broken)
            return;

        var other = args.OtherEntity;
        var contacts = EnsureComp<MechImpactContactsComponent>(uid).Contacts;
        var count = contacts.GetValueOrDefault(other);
        contacts[other] = count + 1;
        var pair = (uid, other);
        if (count != 0 && !_mechImpacts.ContainsKey(pair))
            return;

        var ourCenter = _impactTransform.GetWorldPosition(uid);
        var point = args.WorldPoints[0];
        var normal = args.WorldNormal;
        // The event supplies the same normal to both bodies. Orient it from the
        // mech toward its contact point, which also works for off-center grid hits.
        if (Vector2.Dot(normal, point - ourCenter) < 0f)
            normal = -normal;

        var closingSpeed = Vector2.Dot(GetContactVelocity(uid, args.OurBody, point) -
            GetContactVelocity(other, args.OtherBody, point), normal);
        if (closingSpeed <= flight.SafeImpactSpeed)
            return;

        var inverseMass = args.OurBody.InvMass + args.OtherBody.InvMass;
        if (inverseMass <= 0f)
            return;

        // Estimate the normal impulse from the pre-contact relative motion and reduced mass.
        var excessSpeed = closingSpeed - flight.SafeImpactSpeed;
        var impulse = excessSpeed / inverseMass;
        var severity = excessSpeed / MathF.Max(1f, flight.CriticalImpactSpeed - flight.SafeImpactSpeed);
        if (!TryComp<MechComponent>(uid, out var impactMech))
            return;

        var criticalDamage = MathF.Min(
            flight.CriticalImpactDamage,
            impactMech.MaxIntegrity.Float() * 1.25f);

        var damage = criticalDamage * severity * impulse * args.OurBody.InvMass /
            MathF.Max(1f, flight.CriticalImpactSpeed - flight.SafeImpactSpeed);
        _mechImpacts[pair] = MathF.Max(_mechImpacts.GetValueOrDefault(pair), damage);
    }

    private Vector2 GetContactVelocity(EntityUid uid, PhysicsComponent body, Vector2 point)
    {
        var xform = Transform(uid);
        var offset = point - _impactTransform.GetWorldPosition(xform);
        var centerOffset = _impactTransform.GetWorldRotation(xform).RotateVec(body.LocalCenter);
        var (velocity, angularVelocity) = _impactPhysics.GetMapVelocities(uid, body, xform);
        return velocity + TangentialVelocity(offset, angularVelocity) -
            TangentialVelocity(centerOffset, body.AngularVelocity);
    }

    private void OnMechImpactEnd(EntityUid uid, MechSpaceFlightComponent flight, ref EndCollideEvent args)
    {
        if (!args.OurFixture.Hard || !args.OtherFixture.Hard ||
            !TryComp<MechImpactContactsComponent>(uid, out var impacts) ||
            !impacts.Contacts.TryGetValue(args.OtherEntity, out var count))
            return;

        if (count <= 1)
            impacts.Contacts.Remove(args.OtherEntity);
        else
            impacts.Contacts[args.OtherEntity] = count - 1;
    }

    private static Vector2 TangentialVelocity(Vector2 offset, float angularVelocity) =>
        new(-offset.Y * angularVelocity, offset.X * angularVelocity);
}

[RegisterComponent]
public sealed partial class MechImpactContactsComponent : Component
{
    public readonly Dictionary<EntityUid, int> Contacts = new();
}
