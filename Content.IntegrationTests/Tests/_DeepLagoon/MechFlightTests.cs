using System.Linq;
using System.Numerics;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Mech.Systems;
using Content.Shared.Atmos;
using Content.Shared.CombatMode;
using Content.Shared.Mech;
using Content.Shared.Projectiles;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Weapons.Ranged.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class MechFlightTests
{
    [Test]
    public async Task FlightCapabilityAndSpeedAreDefinedByChassis()
    {
        await using var pair = await PoolManager.GetServerClient();
        var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();

        await pair.Server.WaitAssertion(() =>
        {
            var referenceSpeed = ShuttleFlightLimits.MaxSpeed(3f, 100f);
            foreach (var id in new[] { "MechRipley", "MechRipley2", "MechClarke", "MechGygax",
                "MechDurand" })
            {
                Assert.That(prototypes.Index<EntityPrototype>(id).Components.ContainsKey("MechSpaceFlight"), Is.False, id);
            }

            foreach (var id in new[] { "AFInterceptor", "AFInterceptorM", "AFFlail", "AFFlailTSF", "AFFlailPDV", "AFFlailE", "AFFlailETSF",
                "AFFlailEPDV", "AFMace", "AFMaceTSF", "AFMacePDV" })
            {
                var flight = (MechSpaceFlightComponent) prototypes.Index<EntityPrototype>(id).Components["MechSpaceFlight"].Component;
                Assert.That(flight.Active, Is.False, id);
                Assert.That(flight.MaxSpeed, Is.InRange(referenceSpeed, referenceSpeed * 1.35f), id);
                Assert.That(flight.MaxSpeed / flight.ForwardAcceleration, Is.InRange(1.3f, 2f), id);
                Assert.That(flight.MaxSpeed / flight.BrakeAcceleration, Is.InRange(0.75f, 1.25f), id);
                Assert.That(flight.EnergyPerSecond, Is.InRange(3f, 3.6f), id);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PoweredFlightAcceleratesBrakesAndCoastsAfterBatteryRemoval()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var physics = entities.System<SharedPhysicsSystem>();
        var mechSystem = entities.System<MechSystem>();
        var tickRate = (int) server.ResolveDependency<IGameTiming>().TickRate;
        EntityUid mech = default;
        MechSpaceFlightComponent flight = default!;

        await server.WaitAssertion(() =>
        {
            var space = new EntityCoordinates(map.MapUid, 1000f, 1000f);
            mech = entities.SpawnEntity("AFFlail", space);
            var pilot = entities.SpawnEntity("MobHuman", space);
            var battery = entities.SpawnEntity("PowerCellHigh", space);
            mechSystem.InsertBattery(mech, battery);
            Assert.That(mechSystem.TryInsert(mech, pilot), Is.True);
            flight = entities.GetComponent<MechSpaceFlightComponent>(mech);
            flight.Active = true;
            flight.HeldButtons = ShuttleButtons.StrafeUp;
        });

        await server.WaitRunTicks(tickRate * 3);
        await server.WaitAssertion(() =>
        {
            Assert.That(physics.GetMapLinearVelocity(mech).Length(), Is.EqualTo(flight.MaxSpeed).Within(0.5f));
            physics.SetAngularVelocity(mech, 4f);
            flight.HeldButtons = ShuttleButtons.Brake;
        });

        await server.WaitRunTicks(tickRate * 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(physics.GetMapLinearVelocity(mech).Length(), Is.LessThan(0.2f));
            Assert.That(physics.GetMapAngularVelocity(mech), Is.EqualTo(0f).Within(0.1f));
            mechSystem.RemoveBattery(mech);
            physics.SetLinearVelocity(mech, Vector2.UnitX * 10f);
            physics.SetAngularVelocity(mech, 2f);
            flight.HeldButtons = ShuttleButtons.Brake;
        });

        await server.WaitRunTicks(tickRate);
        await server.WaitAssertion(() =>
        {
            Assert.That(physics.GetMapLinearVelocity(mech).X, Is.GreaterThan(9f));
            Assert.That(physics.GetMapAngularVelocity(mech), Is.EqualTo(2f).Within(0.1f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PilotHasCabinPressureAndCanAimAtDistantRadarContact()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var space = new EntityCoordinates(map.MapUid, 1000f, 1000f);
            var mech = entities.SpawnEntity("AFFlail", space);
            var pilot = entities.SpawnEntity("MobHuman", space);
            var collision = new PreventCollideEvent(mech, pilot,
                entities.GetComponent<PhysicsComponent>(mech),
                entities.GetComponent<PhysicsComponent>(pilot), null!, null!);
            entities.EventBus.RaiseLocalEvent(mech, ref collision);
            Assert.That(collision.Cancelled, Is.True, "A pedestrian must be able to cross the mech.");

            var system = entities.System<MechSystem>();
            system.InsertBattery(mech, entities.SpawnEntity("PowerCellHigh", space));
            Assert.That(system.TryInsert(mech, pilot), Is.True);
            var air = entities.System<AtmosphereSystem>().GetContainingMixture(pilot);
            Assert.That(air?.Pressure, Is.EqualTo(Atmospherics.OneAtmosphere).Within(1));
            Assert.That(air!.GetMoles(Gas.Oxygen) / air.TotalMoles, Is.EqualTo(Atmospherics.OxygenStandard).Within(0.001));

            var weapon = entities.SpawnEntity("HeavyMechCannon", space);
            system.InsertEquipment(mech, weapon);
            entities.GetComponent<MechComponent>(mech).CurrentSelectedEquipment = weapon;
            entities.System<SharedCombatModeSystem>().SetInCombatMode(pilot, true);
            var target = new EntityCoordinates(map.MapUid, 1064f, 1048f);
            var msg = new MechRadarFireMessage(entities.GetNetCoordinates(target), entities.GetNetEntity(weapon))
            {
                UiKey = RadarConsoleUiKey.Key,
                Actor = pilot,
            };
            var gun = entities.GetComponent<GunComponent>(weapon);
            var before = gun.NextFire;
            entities.EventBus.RaiseLocalEvent(mech, msg);
            Assert.That(gun.NextFire, Is.GreaterThan(before), "The selected cannon must fire.");
            var projectile = entities.EntityQuery<ProjectileComponent>().First(p => p.Weapon == weapon);
            var velocity = entities.GetComponent<PhysicsComponent>(projectile.Owner).LinearVelocity;
            Assert.That(Vector2.Dot(Vector2.Normalize(velocity), new Vector2(0.8f, 0.6f)), Is.GreaterThan(0.97f));
            Assert.That(gun.ShootCoordinates, Is.Not.Null);
            var direction = Vector2.Normalize(gun.ShootCoordinates!.Value.Position - space.Position);
            Assert.That(Vector2.Distance(direction, new Vector2(0.8f, 0.6f)), Is.LessThan(0.001f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ImpactDamageUsesClosingSpeedRatherThanWorldSpeed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var physics = entities.System<SharedPhysicsSystem>();
        EntityUid coastingA = default, coastingB = default, headOnA = default, headOnB = default;

        await server.WaitAssertion(() =>
        {
            coastingA = entities.SpawnEntity("AFMace", new EntityCoordinates(map.MapUid, 1000f, 1000f));
            coastingB = entities.SpawnEntity("AFMace", new EntityCoordinates(map.MapUid, 1002.7f, 1000f));
            headOnA = entities.SpawnEntity("AFMace", new EntityCoordinates(map.MapUid, 1100f, 1000f));
            headOnB = entities.SpawnEntity("AFMace", new EntityCoordinates(map.MapUid, 1108f, 1000f));
            physics.SetLinearVelocity(coastingA, Vector2.UnitY * 60f);
            physics.SetLinearVelocity(coastingB, Vector2.UnitY * 60f);
            physics.SetLinearVelocity(headOnA, Vector2.UnitX * 54f);
            physics.SetLinearVelocity(headOnB, -Vector2.UnitX * 54f);
        });

        await server.WaitRunTicks(12);
        await server.WaitAssertion(() =>
        {
            foreach (var uid in new[] { coastingA, coastingB })
            {
                var mech = entities.GetComponent<MechComponent>(uid);
                Assert.That(mech.Integrity, Is.EqualTo(mech.MaxIntegrity));
            }

            foreach (var uid in new[] { headOnA, headOnB })
                Assert.That(!entities.TryGetComponent<MechComponent>(uid, out var mech) || mech.Broken, Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
