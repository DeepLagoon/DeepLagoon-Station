using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.Performance;
using Content.Server._Mono.Cleanup;
using Content.Server._Mono.Spawning;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Prototypes;
using Content.Server.Worldgen.Systems;
using Content.Server.Worldgen.Systems.Debris;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.Ghost;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Location = Content.Server.Worldgen.Systems.Debris.WorldgenDronePopulation.Location;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    [Test]
    public void WorldgenDroneGroupsMergeAndSplitWithoutCountingTheSameDroneTwice()
    {
        var population = new WorldgenDronePopulation();
        static Location At(float x) => new(new EntityUid(1), new Vector2(x, 0));
        void Arrange(float second, bool bridge, int left, int right)
        {
            population.Clear();
            population.AddShip(new EntityUid(2), At(0));
            population.AddShip(new EntityUid(2), At(0)); // Another passenger.
            population.AddShip(new EntityUid(3), At(second));
            if (bridge)
                population.AddShip(new EntityUid(4), At(1500));
            for (var i = 0; i < left; i++)
                population.AddDrone(new EntityUid(10 + i), At(0));
            for (var i = 0; i < right; i++)
                population.AddDrone(new EntityUid(20 + i), At(second));
        }

        Arrange(3000, false, 3, 3);
        population.AddDrone(new EntityUid(30), At(1400));
        Assert.That(population.CanSpawn(At(0)), Is.False);
        Assert.That(population.CanSpawn(At(3000)), Is.True);
        Arrange(3000, false, 3, 3);
        population.AddDrone(new EntityUid(30), At(1500));
        Assert.That(population.CanSpawn(At(0)), Is.False, "Tie goes to the lower ship ID.");
        Assert.That(population.CanSpawn(At(3000)), Is.True);

        Arrange(2000, false, 4, 4);
        Assert.That(population.CanSpawn(At(0)), Is.False);
        Assert.That(population.Drones, Has.Count.EqualTo(8));
        Assert.That(population.Drones.Any(d => d.OutOfRange), Is.False);
        Arrange(2000, false, 4, 1);
        Assert.That(population.CanSpawn(At(0)), Is.True);
        Arrange(2000.1f, false, 4, 1);
        Assert.That(population.CanSpawn(At(0)), Is.False);
        Assert.That(population.CanSpawn(At(2000.1f)), Is.True);
        Arrange(3000, true, 3, 3);
        Assert.That(population.CanSpawn(At(0)), Is.False);
        Assert.That(population.CanSpawn(At(3000)), Is.False);
        Arrange(3000, true, 3, 2);
        Assert.That(population.CanSpawn(At(3000)), Is.True);
    }

    [Test]
    public void WorldgenDroneGlobalLimitIncludesEvaAndCountsAcrossMaps()
    {
        var population = new WorldgenDronePopulation();
        var ship = new Location(new EntityUid(1), Vector2.Zero);
        var eva = new Location(new EntityUid(2), Vector2.Zero);
        population.AddPlayer(eva);
        population.AddShip(new EntityUid(3), ship);
        Assert.That(population.CanSpawn(eva), Is.False);
        Assert.That(population.InRange(ship with { Center = new Vector2(1200, 1600) }), Is.True);
        Assert.That(population.InRange(ship with { Center = new Vector2(1200, 1601) }), Is.False);
        for (var i = 0; i < 24; i++)
            population.AddDrone(new EntityUid(10 + i), eva with { Center = new Vector2(2000, 0) });
        Assert.That(population.Drones.Any(d => d.OutOfRange), Is.False);
        Assert.That(population.CanSpawn(ship), Is.True);
        population.AddDrone(new EntityUid(34), eva);
        Assert.That(population.CanSpawn(ship), Is.False);
        population.AddDrone(new EntityUid(35), eva with { Center = new Vector2(2000.1f, 0) });
        Assert.That(population.Drones.Last().OutOfRange, Is.True);
    }

    private static Entity<MapGridComponent> DroneTestGrid(Harness pair, SpaceMap map, float x)
    {
        var em = pair.Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var grid = maps.CreateGridEntity(map.MapId);
        maps.SetTile(grid, Vector2i.Zero, new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId));
        em.System<SharedTransformSystem>().SetWorldPosition(grid.Owner, new Vector2(x, 0));
        return grid;
    }

    [Test]
    public async Task WorldgenDroneApproachGatesRealNestedRollsAndBurnsFullAttempts()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var session = await pair.Server.AddDummySession();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            ProtoId<WorldgenConfigPrototype> defaultWorld = "MonoDefault";
            var config = pair.Server.ResolveDependency<IPrototypeManager>().Index(defaultWorld);
            Assert.That(config.Components.ContainsKey("WorldgenDronePopulation"), Is.True);
            em.AddComponent<WorldgenDronePopulationComponent>(map.MapUid);
            var placer = em.System<DebrisFeaturePlacerSystem>();
            var world = em.System<WorldControllerSystem>();
            var first = CreateDroneCell(pair, map, "DLDroneNestedTableTest");
            var second = world.GetOrCreateChunk(new Vector2i(1, 0), map.MapUid)!.Value;
            em.AddComponent<LoadedChunkComponent>(second);
            em.RemoveComponent<LoadedChunkComponent>(second);
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty);

            var ship = DroneTestGrid(pair, map, 5000);
            em.EnsureComponent<ShuttleComponent>(ship);
            var transform = em.System<SharedTransformSystem>();
            var body = em.SpawnAttachedTo(null, new EntityCoordinates(map.MapUid, new Vector2(300, 0)));
            Assert.That(pair.Server.PlayerMan.SetAttachedEntity(session, body), Is.True);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty, "EVA cannot trigger a spawn.");
            transform.SetCoordinates(body, new EntityCoordinates(ship, new Vector2(.5f)));
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty, "A loaded point beyond 2 km waits.");
            transform.SetWorldPosition(ship.Owner, new Vector2(-500, 0));
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty, "A bare grid under a player is not a ship.");
            em.EnsureComponent<StationMemberComponent>(ship);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty, "Stations cannot trigger a spawn.");
            // Shipyard and parking create station membership for player vessels.
            em.EnsureComponent<VesselComponent>(ship).VesselId = "Keelback";
            placer.UpdateDronePopulation();
            var original = DroneGrids(em, map.MapUid).Single();
            Assert.That(em.GetComponent<NpcDroneCleanupComponent>(original).WorldGenerated, Is.True);
            Assert.That(em.HasComponent<Content.Server.Worldgen.Components.Debris.OwnedDebrisComponent>(original), Is.True);
            Assert.That(em.HasComponent<LoadedChunkComponent>(first), Is.True);

            for (var x = 2; x <= 6; x++)
            {
                var chunk = world.GetOrCreateChunk(new Vector2i(x, 0), map.MapUid)!.Value;
                em.AddComponent<LoadedChunkComponent>(chunk);
            }
            Assert.That(DroneGrids(em, map.MapUid), Has.Count.EqualTo(4));
            em.DeleteEntity(original);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Has.Count.EqualTo(3), "No backlog after a full limit.");
            var marker = em.SpawnAttachedTo("SpawnDroneMote", new EntityCoordinates(map.MapUid, new Vector2(7000, 0)));
            var manual = em.GetComponent<GridSpawnerComponent>(marker).SpawnedGrid!.Value;
            Assert.That(em.GetComponent<NpcDroneCleanupComponent>(manual).WorldGenerated, Is.False);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Does.Contain(manual));
            pair.Server.PlayerMan.SetAttachedEntity(session, null);
        });
        await Finish(pair, disk);
    }

    [Test]
    public async Task WorldgenDroneActivePilotTriggersSpawnAndRealHullLeavesOnDeparture()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid original = default;
        await pair.Server.WaitAssertion(() =>
        {
            em.AddComponent<WorldgenDronePopulationComponent>(map.MapUid);
            var chunk = CreateDroneCell(pair, map, "SpawnDroneMote");
            var placer = em.System<DebrisFeaturePlacerSystem>();
            var ship = DroneTestGrid(pair, map, 500);
            em.EnsureComponent<ShuttleComponent>(ship);
            var helm = em.SpawnAttachedTo(null, new EntityCoordinates(ship, new Vector2(.5f)));
            var console = em.EnsureComponent<ShuttleConsoleComponent>(helm);
            var remote = em.SpawnAttachedTo(null, new EntityCoordinates(map.MapUid, new Vector2(3000, 0)));
            var pilot = em.EnsureComponent<PilotComponent>(remote);
            pilot.Console = helm;
            console.SubscribedPilots.Add(remote);
            em.EnsureComponent<GhostComponent>(remote);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty);
            em.RemoveComponent<GhostComponent>(remote);
            placer.UpdateDronePopulation();
            original = DroneGrids(em, map.MapUid).Single();
            var drone = em.GetComponent<NpcDroneCleanupComponent>(original);
            foreach (var engine in drone.LinearEngines)
            {
                if (em.TryGetComponent<ApcPowerReceiverComponent>(engine, out var power))
                    power.Powered = true;
                var motor = em.GetComponent<ThrusterComponent>(engine);
                var thrusters = em.System<ThrusterSystem>();
                if (thrusters.CanEnable(engine, motor))
                    thrusters.EnableThruster(engine, motor);
            }
            Assert.That(em.System<AgeCleanupSystem>().IsActiveWorldDrone(original, drone), Is.True);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Does.Contain(original));
            console.SubscribedPilots.Clear();
            pilot.Console = null;
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty, "An empty shuttle cannot retain a drone.");
            Assert.That(em.GetComponent<Content.Server.Worldgen.Components.Debris.DebrisFeaturePlacerControllerComponent>(chunk)
                .OwnedDebris, Is.Empty);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty);
        });
        await Pump(pair, () => !em.EntityExists(original));
        await Finish(pair, disk);
    }

    [Test]
    public async Task WorldgenDroneRecoveredThrustTrimsFarthestUnprotectedAndKeepsWrecks()
    {
        await using var pair = await StartHarness();
        var session = await pair.Server.AddDummySession();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            em.AddComponent<WorldgenDronePopulationComponent>(map.MapUid);
            var placer = em.System<DebrisFeaturePlacerSystem>();
            var age = em.System<AgeCleanupSystem>();
            var body = em.SpawnAttachedTo(null, new EntityCoordinates(map.MapUid, new Vector2(-5, 0)));
            Assert.That(pair.Server.PlayerMan.SetAttachedEntity(session, body), Is.True);
            var thrusters = em.System<ThrusterSystem>();
            em.SpawnAttachedTo("NpcDroneAiMedusa", map.GridCoords);
            var engine = PoweredDroneEngine(em, map);
            var motor = em.GetComponent<ThrusterComponent>(engine);
            var recovering = em.EnsureComponent<NpcDroneCleanupComponent>(map.Grid);
            recovering.WorldGenerated = true;
            age.RegisterDroneStock(map.Grid.Owner, recovering);
            thrusters.DisableThruster(engine, motor);

            var other = new EntityUid[27];
            for (var i = 0; i < other.Length; i++)
            {
                var grid = DroneTestGrid(pair, map, (i + 1) * 10);
                var coords = new EntityCoordinates(grid, new Vector2(.5f));
                var core = em.SpawnAttachedTo("NpcDroneAiMedusa", coords);
                var drone = em.EnsureComponent<NpcDroneCleanupComponent>(grid);
                drone.WorldGenerated = true;
                age.RegisterDroneStock(grid.Owner, drone);
                other[i] = grid.Owner;
                if (i == 24)
                    em.SpawnAttachedTo("Crowbar", coords);
                if (i == 25)
                    em.DeleteEntity(core);
                if (i == 26)
                    em.EnsureComponent<Content.Server._Mono.GridClaimer.ClaimableGridComponent>(grid).ClaimedBy.Add(body);
            }

            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Has.Count.EqualTo(28), "25 active, one disabled, one wreck, one claimed.");
            thrusters.EnableThruster(engine, motor);
            Assert.That(age.IsActiveWorldDrone(map.Grid.Owner, recovering), Is.True);
            placer.UpdateDronePopulation();
            var remaining = DroneGrids(em, map.MapUid);
            Assert.That(remaining, Has.Count.EqualTo(27));
            Assert.That(remaining, Does.Not.Contain(other[23]));
            Assert.That(remaining, Does.Contain(other[24]));
            Assert.That(remaining, Does.Contain(other[25]));
            Assert.That(remaining, Does.Contain(other[26]));
            pair.Server.PlayerMan.SetAttachedEntity(session, null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WorldgenDroneRetiresOnlyActiveUnprotectedHullsPastEvaBoundary()
    {
        await using var pair = await StartHarness();
        var session = await pair.Server.AddDummySession();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid stage = default;
        await pair.Server.WaitAssertion(() =>
        {
            em.AddComponent<WorldgenDronePopulationComponent>(map.MapUid);
            var placer = em.System<DebrisFeaturePlacerSystem>();
            em.SpawnAttachedTo("NpcDroneAiMedusa", map.GridCoords);
            var engine = PoweredDroneEngine(em, map);
            var thrusters = em.System<ThrusterSystem>();
            var motor = em.GetComponent<ThrusterComponent>(engine);
            var drone = em.EnsureComponent<NpcDroneCleanupComponent>(map.Grid);
            drone.WorldGenerated = true;
            var age = em.System<AgeCleanupSystem>();
            age.RegisterDroneStock(map.Grid.Owner, drone);
            var body = em.SpawnAttachedTo(null, new EntityCoordinates(map.MapUid, new Vector2(2000.5f, .5f)));
            Assert.That(pair.Server.PlayerMan.SetAttachedEntity(session, body), Is.True);
            var timer = em.EnsureComponent<GridCleanupGridComponent>(map.Grid);
            timer.IgnorePrice = timer.IgnorePowered = timer.IgnoreIFF = true;
            timer.CleanupAccumulator = System.TimeSpan.FromDays(1);
            Assert.That(em.System<GridCleanupSystem>().ShouldCleanupGrid(map.Grid.Owner), Is.False);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Does.Contain(map.Grid.Owner));
            em.System<SharedTransformSystem>().SetWorldPosition(body, new Vector2(2000.6f, .5f));
            thrusters.DisableThruster(engine, motor);
            Assert.That(age.IsActiveWorldDrone(map.Grid.Owner, drone), Is.False);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Does.Contain(map.Grid.Owner));
            thrusters.EnableThruster(engine, motor);
            var cargo = em.SpawnAttachedTo("Crowbar", map.GridCoords);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Does.Contain(map.Grid.Owner));
            em.DeleteEntity(cargo);
            placer.UpdateDronePopulation();
            Assert.That(DroneGrids(em, map.MapUid), Is.Empty);
            stage = em.GetComponent<TransformComponent>(map.Grid).MapUid!.Value;
            Assert.That(em.System<StagedMapDeletionSystem>().IsPending(stage), Is.True);
            pair.Server.PlayerMan.SetAttachedEntity(session, null);
        });
        await Pump(pair, () => !em.EntityExists(stage) && !em.EntityExists(map.Grid.Owner));
        await pair.CleanReturnAsync();
    }
}
