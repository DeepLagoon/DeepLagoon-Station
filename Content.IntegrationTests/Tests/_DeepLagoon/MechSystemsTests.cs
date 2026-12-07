using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server.Lathe;
using Content.Server.Mech.Components;
using Content.Server.Mech.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Emp;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Projectiles;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Spawners;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class MechSystemsTests
{
    [TestCase("AFFlail", "MediumMechDMR", true)]
    [TestCase("AFMace", "MediumMechTOW", true)]
    [TestCase("AFInterceptorM", "MediumMechCoilgun", true)]
    [TestCase("AFMace", "LightMechaSMG", true)]
    [TestCase("AFInterceptorM", "HeavyMechCannon", false)]
    [TestCase("AFInterceptor", "HeavyMechCannon", false)]
    public async Task WeaponCompatibilityFollowsHardpointClass(string chassis, string weapon, bool fits)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var mech = entities.SpawnEntity(chassis, map.GridCoords);
            var gun = entities.SpawnEntity(weapon, map.GridCoords);
            entities.System<MechSystem>().InsertEquipment(mech, gun);
            Assert.That(entities.GetComponent<MechComponent>(mech).EquipmentContainer.Contains(gun), Is.EqualTo(fits));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Flail", "PortableFission")]
    [TestCase("PortableFission", "Flail")]
    public async Task FuelCellRecipeRequiresBothResearchPrerequisites(string first, string second)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var tech = pair.Server.ResolveDependency<IPrototypeManager>().Index<TechnologyPrototype>("MechFuelCells");
        await pair.Server.WaitAssertion(() =>
        {
            var lathe = entities.SpawnEntity("ExosuitFabricator", map.GridCoords);
            var database = entities.EnsureComponent<TechnologyDatabaseComponent>(lathe);
            var researchServer = entities.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords.Offset(Vector2.UnitX));
            var research = entities.System<ResearchSystem>();
            var fabrication = entities.System<LatheSystem>();
            research.Sync(lathe, researchServer, database);
            Assert.That(tech.Cost, Is.EqualTo(80000));
            research.AddTechnology(lathe, "Broadsword", database);
            research.AddTechnology(lathe, first, database);
            Assert.That(research.IsTechnologyAvailable(database, tech), Is.False);
            Assert.That(fabrication.TryGetAvailableRecipes(lathe, out var before), Is.True);
            Assert.That(before!.Any(recipe => recipe.Id == "PowerCageMech"), Is.False);

            research.AddTechnology(lathe, second, database);
            Assert.That(research.IsTechnologyAvailable(database, tech), Is.True);
            Assert.That(fabrication.TryGetAvailableRecipes(lathe, out var prerequisitesOnly), Is.True);
            Assert.That(prerequisitesOnly!.Any(recipe => recipe.Id == "PowerCageMech"), Is.False);

            research.AddTechnology(lathe, tech, database);
            Assert.That(fabrication.TryGetAvailableRecipes(lathe, out var after), Is.True);
            Assert.That(after!.Any(recipe => recipe.Id == "PowerCageMech"), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FuelCellSynchronizesIdleChargeAndKeepsItsEmpLockAfterReinsertion()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        EntityUid cell = default, mech = default;
        await server.WaitAssertion(() =>
        {
            var position = new EntityCoordinates(map.MapUid, 28, 28);
            var system = entities.System<MechSystem>();
            var emp = entities.System<SharedEmpSystem>();
            var battery = entities.System<BatterySystem>();
            mech = entities.SpawnEntity("AFFlail", position);
            cell = entities.SpawnEntity("PowerCageMech", position);
            system.InsertBattery(mech, cell);
            var chassis = entities.GetComponent<MechComponent>(mech);
            var fuel = entities.GetComponent<MechFuelCellComponent>(cell);
            Assert.That(chassis.MaxEnergy.Int(), Is.EqualTo(10000));

            battery.SetCharge(cell, 9000);
            Assert.That(chassis.Energy.Int(), Is.EqualTo(9000));
            battery.SetCharge(cell, 10000);
            for (var hit = 1; hit <= 3; hit++)
            {
                emp.EmpPulse(position, 2, 10000, TimeSpan.FromSeconds(1));
                Assert.That(chassis.Energy.Int(), Is.EqualTo(10000 - hit * 2000));
                Assert.That(fuel.EmpHits, Is.EqualTo(hit));
            }

            Assert.That(chassis.PowerDisabledUntil - timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(40)));
            Assert.That(system.TryChangeEnergy(mech, -1), Is.False);
            Assert.That(battery.TryUseCharge(cell, 1), Is.False);
            system.RemoveBattery(mech);
            system.InsertBattery(mech, cell);
            Assert.That(chassis.IsPowerDisabled(timing.CurTime), Is.True);

            emp.TryEmpEffects(mech, 10000, TimeSpan.FromSeconds(1));
            Assert.That(chassis.Energy.Int(), Is.Zero);
            Assert.That(chassis.PowerDisabledUntil - timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(60)));
            Assert.That(fuel.RechargeBlockedUntil, Is.EqualTo(chassis.PowerDisabledUntil));
            Assert.That(battery.TrySetCharge(cell, 1000), Is.False);
            Assert.That(battery.ChangeCharge(cell, 1000), Is.Zero);
            battery.AddCharge(cell, 1000);
            battery.SetCharge(cell, 1000);
            Assert.That(chassis.Energy.Int(), Is.Zero);
        });
        await server.WaitRunTicks(timing.TickRate * 30);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<MechComponent>(mech).Energy.Int(), Is.Zero);
        });
        await server.WaitRunTicks(timing.TickRate * 32);
        await server.WaitAssertion(() =>
        {
            var chassis = entities.GetComponent<MechComponent>(mech);
            Assert.That(chassis.IsPowerDisabled(timing.CurTime), Is.False);
            Assert.That(chassis.Energy.Int(), Is.Positive, "Passive recharge must resume.");
            entities.System<BatterySystem>().SetCharge(cell, 10000);
            entities.System<SharedEmpSystem>().TryEmpEffects(cell, 10000, TimeSpan.FromSeconds(1));
            Assert.That(chassis.Energy.Int(), Is.EqualTo(8000), "After 60 seconds, a new pulse counts as the first hit.");
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task CrossingDeckEdgeActivatesFlightAndReturningRestoresInfantryMode(bool powered)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var transform = entities.System<SharedTransformSystem>();
        var physics = entities.System<SharedPhysicsSystem>();
        EntityUid mech = default;
        await pair.Server.WaitAssertion(() =>
        {
            mech = entities.SpawnEntity("AFFlail", map.GridCoords);
            var pilot = entities.SpawnEntity("MobHuman", map.GridCoords);
            var system = entities.System<MechSystem>();
            if (powered)
                system.InsertBattery(mech, entities.SpawnEntity("PowerCellHigh", map.GridCoords));
            Assert.That(system.TryInsert(mech, pilot), Is.True);
        });
        await pair.Server.WaitRunTicks(4);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<MechSpaceFlightComponent>(mech).Active, Is.False);
            transform.SetCoordinates(mech, new EntityCoordinates(map.MapUid, 32, 32));
            physics.SetLinearVelocity(mech, new Vector2(2, 0));
        });
        await pair.Server.WaitRunTicks(4);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<MechSpaceFlightComponent>(mech).Active, Is.True);
            Assert.That(physics.GetMapLinearVelocity(mech).X, Is.EqualTo(2).Within(0.05));
            transform.SetCoordinates(mech, map.GridCoords);
            physics.SetLinearVelocity(mech, Vector2.Zero);
        });
        await pair.Server.WaitRunTicks(4);
        await pair.Server.WaitAssertion(() => Assert.That(entities.GetComponent<MechSpaceFlightComponent>(mech).Active, Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TowFiredFromRadarLocksOntoMovingMech()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        EntityUid missile = default, target = default;
        await pair.Server.WaitAssertion(() =>
        {
            var origin = new EntityCoordinates(map.MapUid, 1000, 1000);
            var destination = origin.Offset(new Vector2(250, 0));
            target = entities.SpawnEntity("AFMace", destination);
            entities.System<SharedPhysicsSystem>().SetLinearVelocity(target, new Vector2(0, 12));
            var mech = entities.SpawnEntity("AFInterceptorM", origin);
            var pilot = entities.SpawnEntity("MobHuman", origin);
            var weapon = entities.SpawnEntity("MediumMechTOW", origin);
            PrepareMech(entities, mech, pilot, weapon, origin);
            FireFromRadar(entities, mech, pilot, weapon, destination);
            missile = entities.EntityQuery<ProjectileComponent>().Single(p => p.Weapon == weapon).Owner;
        });
        await pair.Server.WaitRunTicks(30);
        await pair.Server.WaitAssertion(() =>
        {
            var seeker = entities.GetComponent<TargetSeekingComponent>(missile);
            Assert.That(seeker.CurrentTarget, Is.EqualTo(target));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("MediumMechCoilgun", 1300f, true, 0f)]
    [TestCase("MediumMechCoilgun", 1300f, false, 50f)]
    [TestCase("MediumMechDMR", 2300f, true, 50f)]
    [TestCase("MediumMechDMR", 2300f, false, 0f)]
    public async Task MediumProjectileReachesItsRange(string prototype, float range, bool useRadar, float chassisSpeed)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var tickRate = pair.Server.ResolveDependency<IGameTiming>().TickRate;
        var origin = new EntityCoordinates(map.MapUid, 1000, 1000);
        EntityUid projectile = default;
        var speed = 0f;
        await pair.Server.WaitAssertion(() =>
        {
            var mech = entities.SpawnEntity("AFFlail", origin);
            var pilot = entities.SpawnEntity("MobHuman", origin);
            var weapon = entities.SpawnEntity(prototype, origin);
            PrepareMech(entities, mech, pilot, weapon, origin);
            var battery = entities.System<BatterySystem>();
            battery.SetCharge(weapon, 0);
            var physics = entities.System<SharedPhysicsSystem>();
            physics.SetLinearVelocity(mech, new Vector2(chassisSpeed, 0));
            var target = origin.Offset(new Vector2(range, 0));
            var gun = entities.GetComponent<GunComponent>(weapon);
            if (useRadar)
                FireFromRadar(entities, mech, pilot, weapon, target);
            else
                entities.System<GunSystem>().AttemptShoot(mech, weapon, gun, target);
            projectile = entities.EntityQuery<ProjectileComponent>().Single(p => p.Weapon == weapon).Owner;
            speed = physics.GetMapLinearVelocity(projectile).Length();
            Assert.That(speed * entities.GetComponent<TimedDespawnComponent>(projectile).Lifetime, Is.EqualTo(range).Within(0.01));
            var expectedCost = prototype == "MediumMechCoilgun" ? 380 : 190;
            Assert.That(entities.GetComponent<MechComponent>(mech).Energy.Int(), Is.EqualTo(10000 - expectedCost));
        });

        var flightTicks = (int)Math.Floor(range / speed * tickRate);
        await pair.Server.WaitRunTicks(flightTicks - 3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(projectile), Is.True);
            var distance = Vector2.Distance(entities.System<SharedTransformSystem>().GetWorldPosition(projectile), origin.Position);
            Assert.That(distance, Is.InRange(range - 5 * speed / tickRate, range));
        });
        await pair.Server.WaitRunTicks(8);
        await pair.Server.WaitAssertion(() => Assert.That(entities.EntityExists(projectile), Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MetronomeFiresImmediatelyThenEveryQuarterSecondFromRadar()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var origin = new EntityCoordinates(map.MapUid, 1000, 1000);
        var target = origin.Offset(new Vector2(800f, 0f));
        EntityUid mech = default, pilot = default, gun = default;
        await server.WaitAssertion(() =>
        {
            mech = entities.SpawnEntity("AFFlail", origin);
            pilot = entities.SpawnEntity("MobHuman", origin);
            gun = entities.SpawnEntity("HeavyMechCannon", origin);
            PrepareMech(entities, mech, pilot, gun, origin);
            Assert.That(entities.GetComponent<GunComponent>(gun).SelectedMode, Is.EqualTo(SelectiveFire.FullAuto));
        });

        var shots = new List<TimeSpan>();
        for (var tick = 0; tick <= timing.TickRate + 1; tick++)
        {
            await server.WaitAssertion(() =>
            {
                FireFromRadar(entities, mech, pilot, gun, target);
                var count = entities.EntityQuery<ProjectileComponent>().Count(p => p.Weapon == gun);
                Assert.That(count, Is.InRange(shots.Count, shots.Count + 1));
                if (count > shots.Count)
                    shots.Add(timing.CurTime);

                if (tick == 0)
                    Assert.That(count, Is.EqualTo(1), "The initial click must fire immediately.");
            });
            await server.WaitRunTicks(1);
        }

        Assert.That(shots, Has.Count.EqualTo(5));
        for (var shot = 1; shot < shots.Count; shot++)
            Assert.That((shots[shot] - shots[0]).TotalSeconds, Is.EqualTo(shot * 0.25).Within(1d / timing.TickRate + 0.0001));

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RadarCorrectsShotsOnlyForAnUnoccupiedActiveDroneNearTheCursor()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var ballistics = entities.System<MechBallisticsSystem>();
            var physics = entities.System<SharedPhysicsSystem>();
            var grid = map.Grid.Owner;
            var position = ballistics.GetContactPosition(grid, entities.GetComponent<PhysicsComponent>(grid));
            var origin = new EntityCoordinates(map.MapUid, position - Vector2.UnitX * 210f);
            var mech = entities.SpawnEntity("AFFlail", origin);
            var pilot = entities.SpawnEntity("MobHuman", origin);
            var weapon = entities.SpawnEntity("HeavyMechCannon", origin);
            PrepareMech(entities, mech, pilot, weapon, origin);
            physics.SetLinearVelocity(mech, Vector2.UnitY * 50f);

            var gun = entities.GetComponent<GunComponent>(weapon);
            var flight = entities.GetComponent<MechSpaceFlightComponent>(mech);
            var cursor = new EntityCoordinates(map.MapUid, position);
            Assert.That(ballistics.TryGetAim(mech, (weapon, gun), position, Vector2.Zero, out var lead), Is.True);
            Assert.That(Vector2.Distance(lead, position), Is.GreaterThan(8f));

            CheckShot(cursor, position); // An ordinary hull is visual only.
            var drone = entities.AddComponent<NpcDroneCleanupComponent>(grid);
            drone.Cores.Add(entities.SpawnEntity("NpcStationAiRammer", map.GridCoords));
            CheckShot(cursor, lead);
            CheckShot(new EntityCoordinates(map.MapUid, lead + Vector2.UnitY), lead);
            var outside = cursor.Offset(Vector2.UnitY * 9f);
            CheckShot(outside, outside.Position);

            drone.Defeated = true;
            CheckShot(cursor, position);
            drone.Defeated = false;
            var passenger = entities.SpawnEntity("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), passenger);
            CheckShot(cursor, position);

            void CheckShot(EntityCoordinates target, Vector2 expected)
            {
                flight.NextRadarFireAttempt = default;
                gun.NextFire = default;
                physics.SetLinearVelocity(mech, Vector2.UnitY * 50f);
                FireFromRadar(entities, mech, pilot, weapon, target, grid);
                Assert.That(Vector2.Distance(gun.ShootCoordinates!.Value.Position, expected), Is.LessThan(0.05f));
                var projectile = entities.EntityQuery<ProjectileComponent>().Where(p => p.Weapon == weapon).MaxBy(p => p.Owner.Id)!;
                var mapVelocity = physics.GetMapLinearVelocity(projectile.Owner);
                var direction = Vector2.Normalize(expected - origin.Position);
                Assert.That(Vector2.Distance(mapVelocity, direction * gun.ProjectileSpeedModified + Vector2.UnitY * 50f), Is.LessThan(5f));
            }
        });
        await pair.CleanReturnAsync();
    }

    private static void PrepareMech(IEntityManager entities, EntityUid mech, EntityUid pilot, EntityUid weapon, EntityCoordinates origin)
    {
        var system = entities.System<MechSystem>();
        system.InsertBattery(mech, entities.SpawnEntity("PowerCageMech", origin));
        Assert.That(system.TryInsert(mech, pilot), Is.True);
        system.InsertEquipment(mech, weapon);
        entities.GetComponent<MechComponent>(mech).CurrentSelectedEquipment = weapon;
        entities.System<SharedCombatModeSystem>().SetInCombatMode(pilot, true);
    }

    private static void FireFromRadar(IEntityManager entities, EntityUid mech, EntityUid pilot, EntityUid weapon, EntityCoordinates target,
        EntityUid? candidate = null)
    {
        var message = new MechRadarFireMessage(entities.GetNetCoordinates(target), entities.GetNetEntity(weapon), entities.GetNetEntity(candidate))
        {
            Actor = pilot,
            UiKey = RadarConsoleUiKey.Key,
        };
        entities.EventBus.RaiseLocalEvent(mech, message);
    }
}
