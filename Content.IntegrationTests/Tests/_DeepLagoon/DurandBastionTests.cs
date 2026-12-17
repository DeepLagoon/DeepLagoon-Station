using System.Numerics;
using Content.Server.Mech.Systems;
using Content.Server.Power.EntitySystems;
using Content.Shared._DeepLagoon.Mech;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class DurandBastionTests
{
    [Test]
    public async Task BastionDeploysInFrontAndRetractsWhenPilotLeaves()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var mechs = em.System<MechSystem>();
        await server.WaitAssertion(() =>
        {
            var mech = em.SpawnEntity("MechDurandBattery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            var component = em.GetComponent<DurandBastionComponent>(mech);
            var chassis = em.GetComponent<MechComponent>(mech);
            var initialBody = em.GetComponent<PhysicsComponent>(mech).BodyType;

            em.EventBus.RaiseLocalEvent(mech, new DurandBastionToggleEvent { Performer = pilot });
            Assert.That(component.Active, Is.False, "An outside player cannot deploy the shield.");

            Assert.That(mechs.TryInsert(mech, pilot), Is.True);
            var energy = chassis.Energy;
            em.EventBus.RaiseLocalEvent(mech, new DurandBastionToggleEvent { Performer = pilot });
            Assert.That(component.Active, Is.True);
            Assert.That(chassis.Energy < energy, Is.True);
            Assert.That(em.GetComponent<InputMoverComponent>(mech).CanMove, Is.False);
            Assert.That(component.Barrier, Is.Not.Null);

            Assert.That(component.Integrity, Is.EqualTo(DurandBastionComponent.MaxIntegrity));
            var shield = component.Barrier!.Value;
            var blunt = server.ResolveDependency<IPrototypeManager>().Index<DamageTypePrototype>("Blunt");
            var beforeHit = chassis.Energy.Float();
            em.System<DamageableSystem>().TryChangeDamage(shield, new DamageSpecifier(blunt, 100),
                ignoreResistances: true);
            Assert.That(component.Integrity, Is.EqualTo(DurandBastionComponent.MaxIntegrity - 100));
            Assert.That(chassis.Energy.Float(), Is.EqualTo(beforeHit - 100 * component.EnergyPerDamage).Within(0.05f));
            Assert.That(component.Active, Is.True);
            Assert.That(em.HasComponent<DurandBastionBarrierComponent>(shield), Is.True);
            var mechTransform = em.GetComponent<TransformComponent>(mech);
            var shieldTransform = em.GetComponent<TransformComponent>(shield);
            Assert.That(mechTransform.Anchored, Is.True);
            var forward = mechTransform.LocalRotation.ToWorldVec();
            Assert.That((shieldTransform.LocalPosition - mechTransform.LocalPosition).Length(), Is.LessThan(0.05f));
            Assert.That((shieldTransform.LocalRotation.RotateVec(Vector2.UnitY) - forward).Length(), Is.LessThan(0.05f));
            Assert.That(em.GetComponent<FixturesComponent>(shield).Fixtures.Count,
                Is.EqualTo(DurandBastionBarrierComponent.Segments));

            Assert.That(mechs.TryEject(mech), Is.True);
            Assert.That(component.Barrier, Is.Null);
            Assert.That(mechTransform.Anchored, Is.False);
            Assert.That(em.GetComponent<PhysicsComponent>(mech).BodyType, Is.EqualTo(initialBody));
            Assert.That(component.Active, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task BastionRetractsWhenAHitExhaustsIntegrityOrCharge(bool lowCharge)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        EntityUid mech = default;
        await server.WaitAssertion(() =>
        {
            mech = em.SpawnEntity("MechDurandBattery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(em.System<MechSystem>().TryInsert(mech, pilot), Is.True);
            em.EventBus.RaiseLocalEvent(mech, new DurandBastionToggleEvent { Performer = pilot });
            var chassis = em.GetComponent<MechComponent>(mech);
            var bastion = em.GetComponent<DurandBastionComponent>(mech);
            Assert.That(bastion.Active, Is.True);
            if (lowCharge)
                em.System<BatterySystem>().SetCharge(chassis.BatterySlot.ContainedEntity!.Value, 10f);

            var blunt = server.ResolveDependency<IPrototypeManager>().Index<DamageTypePrototype>("Blunt");
            var hit = new DamageSpecifier(blunt, lowCharge ? 100 : DurandBastionComponent.MaxIntegrity + 100);
            em.System<DamageableSystem>().TryChangeDamage(bastion.Barrier!.Value, hit, ignoreResistances: true);
            if (lowCharge)
                Assert.That(chassis.Energy.Float(), Is.Zero, "The hit consumes the remaining battery charge.");
            else
                Assert.That(bastion.Integrity, Is.Zero);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<DurandBastionComponent>(mech).Active, Is.False);
            Assert.That(em.GetComponent<TransformComponent>(mech).Anchored, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BastionCannotDeployInOpenSpace()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var space = map.MapCoords.Offset(new Vector2(50, 0));
            var mech = em.SpawnEntity("MechDurandBattery", space);
            var pilot = em.SpawnEntity("MobHuman", space);
            var chassis = em.GetComponent<MechComponent>(mech);
            Assert.That(em.GetComponent<TransformComponent>(mech).GridUid, Is.Null);
            Assert.That(em.System<MechSystem>().TryInsert(mech, pilot), Is.True);

            var charge = chassis.Energy;
            em.EventBus.RaiseLocalEvent(mech, new DurandBastionToggleEvent { Performer = pilot });
            Assert.That(em.GetComponent<DurandBastionComponent>(mech).Active, Is.False);
            Assert.That(chassis.Energy, Is.EqualTo(charge));
        });
        await pair.CleanReturnAsync();
    }
}
