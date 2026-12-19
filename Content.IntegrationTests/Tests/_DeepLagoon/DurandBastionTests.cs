using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server.Mech.Systems;
using Content.Server.Power.EntitySystems;
using Content.Shared._DeepLagoon.Mech;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class DurandBastionTests
{
    // BaseMech opts out of normal map saves. Also exercise a snapshot that retains the chassis.
    [TestPrototypes]
    private const string SavedDurand = """
        - type: entity
          id: TestSavedDurand
          parent: MechDurandBattery
          save: true
        - type: entity
          id: TestSavedDurandPilot
          components:
          - type: InputMover
          - type: Actions
          - type: Eye
          - type: ContentEye
        """;

    [TestCase("MechDurandBattery", false)]
    [TestCase("TestSavedDurand", true)]
    public async Task GridRoundTripRetractsBastionAndRestoresMovement(string prototype, bool savesMech)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var mechs = em.System<MechSystem>();
            var mech = em.SpawnEntity(prototype, map.GridCoords);
            var pilot = em.SpawnEntity(savesMech ? "TestSavedDurandPilot" : "MobHuman", map.GridCoords);
            var bodyType = em.GetComponent<PhysicsComponent>(mech).BodyType;
            Assert.That(mechs.TryInsert(mech, pilot), Is.True);
            em.EventBus.RaiseLocalEvent(mech, new DurandBastionToggleEvent { Performer = pilot });
            Assert.That(em.GetComponent<DurandBastionComponent>(mech).Active, Is.True);

            var loader = em.System<MapLoaderSystem>();
            using var writer = new StringWriter();
            Assert.That(loader.TrySaveGrid(map.Grid, writer), Is.True);
            using var reader = new StringReader(writer.ToString());
            Assert.That(loader.TryLoadGrid(map.MapId, reader, "bastion", out var loaded, offset: new Vector2(20, 0)), Is.True);
            var children = em.GetComponent<TransformComponent>(loaded!.Value.Owner).ChildEnumerator;
            EntityUid restored = default;
            while (children.MoveNext(out var child))
            {
                Assert.That(em.HasComponent<DurandBastionBarrierComponent>(child), Is.False);
                if (em.HasComponent<DurandBastionComponent>(child))
                    restored = child;
            }
            Assert.That(restored.IsValid(), Is.EqualTo(savesMech));
            if (!savesMech)
                return;

            var bastion = em.GetComponent<DurandBastionComponent>(restored);
            Assert.That(bastion.Active, Is.False);
            Assert.That(em.GetComponent<TransformComponent>(restored).Anchored, Is.False);
            Assert.That(em.GetComponent<PhysicsComponent>(restored).BodyType, Is.EqualTo(bodyType));
            Assert.That(mechs.TryEject(restored), Is.True);
            var replacement = em.SpawnEntity("MobHuman", em.GetComponent<TransformComponent>(restored).Coordinates);
            Assert.That(mechs.TryInsert(restored, replacement), Is.True);
            Assert.That(em.GetComponent<InputMoverComponent>(restored).CanMove, Is.True);
            var chassis = em.GetComponent<MechComponent>(restored);
            Assert.That(chassis.BatterySlot.ContainedEntity, Is.Not.Null);
            var cell = em.GetComponent<Content.Shared.Power.Components.BatteryComponent>(chassis.BatterySlot.ContainedEntity!.Value);
            Assert.That(chassis.Energy.Float(), Is.EqualTo(cell.CurrentCharge).Within(0.01f));
            Assert.That(chassis.Energy.Float(), Is.GreaterThan(bastion.DeployEnergy));
            em.EventBus.RaiseLocalEvent(restored, new DurandBastionToggleEvent { Performer = replacement });
            Assert.That(bastion.Active, Is.True);
        });
        await pair.CleanReturnAsync();
    }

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
            var transforms = em.System<SharedTransformSystem>();
            transforms.SetLocalRotation(map.Grid, Angle.FromDegrees(37));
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

            var world = transforms.GetWorldMatrix(shield);
            var fixtures = em.GetComponent<FixturesComponent>(shield).Fixtures;
            const float half = DurandBastionBarrierComponent.HalfAngle;
            const float width = DurandBastionBarrierComponent.Thickness / 2;
            for (var i = 0; i < DurandBastionBarrierComponent.Segments; i++)
            {
                var polygon = (PolygonShape) fixtures[$"shield-{i + 1:00}"].Shape;
                foreach (var edge in new[] { i, i + 1 })
                foreach (var side in new[] { -width, width })
                {
                    var angle = -half + 2 * half * edge / DurandBastionBarrierComponent.Segments;
                    var local = DurandBastionBarrierComponent.LocalPoint(angle, DurandBastionBarrierComponent.Radius + side);
                    var drawn = Vector2.Transform(local, world);
                    Assert.That(polygon.Vertices.Any(v => Vector2.Distance(Vector2.Transform(v, world), drawn) < 0.0001f), Is.True);
                }
            }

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
