#nullable enable
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.Performance;
using Content.Server._DeepLagoon.Voyages;
using Content.Server._NF.Salvage;
using Content.Server.Mind;
using Content.Server.Salvage;
using Content.Server.Salvage.Expeditions;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Shared._DeepLagoon.Voyages;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.GameTicking;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class SectorGenerationCleanupTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [Test]
    public async Task RejectedDepartureCannotCancelTheSameNumberedRetry()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var retirement = e.System<StagedMapDeletionSystem>();
        var sector = new Generation(e, home.Grid, home.MapUid, home.GridCoords);
        var first = Request();
        var retry = Request(); // Identical values, distinct generation.
        EntityUid rejected = default;
        await pair.Server.WaitAssertion(() =>
        {
            sector.Install();
            sector.Start(first);
            rejected = sector.Publish(first);
            sector.Result(first, false);
            Assert.That(retirement.IsPending(rejected), Is.True);
            Assert.That(sector.Loading, Is.False);
            Assert.That(sector.Created, Is.False);
            Assert.That(sector.Surface, Is.Null);
            Assert.That(sector.Data.ActiveMission, Is.Zero);

            // Use the real salvage job, including map generation and the first FTL request.
            sector.Start(retry, generate: true);
            sector.Result(first, false);
            sector.Result(first, true);
            Assert.That(sector.Loading, Is.True);
            Assert.That(sector.Created, Is.False);
            Assert.That(sector.Data.ActiveMission, Is.EqualTo(retry.Index));

            // A previous surface for the same ship can finally shut down while this job is active.
            var old = sector.MakeMap(first);
            e.GetComponent<SalvageExpeditionComponent>(old).Stage = ExpeditionStage.Running;
            e.DeleteEntity(old);
            Assert.That(sector.Data.ActiveMission, Is.EqualTo(retry.Index));
            Assert.That(sector.Data.Cooldown, Is.False);
        });

        await PoolManager.WaitUntil(pair.Server, () =>
            !e.EntityExists(rejected) && e.HasComponent<FTLComponent>(home.Grid) && sector.Created, 1800);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(sector.Surface, Is.Not.Null);
            var active = sector.Surface!.Value;
            var target = e.GetComponent<FTLComponent>(home.Grid).TargetCoordinates;
            Assert.That(target.EntityId, Is.EqualTo(active));
            Assert.That(sector.Loading, Is.False);
            sector.Result(first, false);
            sector.Result(retry, false); // A second completion cannot roll back accepted FTL.
            Assert.That(sector.Data.ActiveMission, Is.EqualTo(retry.Index));
            Assert.That(sector.Surface, Is.EqualTo(active));
            Assert.That(retirement.IsPending(active), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DestroyedHullOnlyReleasesItsUnlandedSurface(bool departureAccepted)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var retirement = e.System<StagedMapDeletionSystem>();
        var sector = new Generation(e, home.Grid, home.MapUid, home.GridCoords);
        var request = Request();
        EntityUid surface = default;
        await pair.Server.WaitAssertion(() =>
        {
            sector.Install();
            sector.Start(request);
            surface = sector.Publish(request);
            if (departureAccepted)
            {
                sector.Result(request, true);
                Assert.That(sector.Created, Is.True);
                e.GetComponent<SalvageExpeditionComponent>(surface).ReturnLocations[home.Grid] =
                    (home.GridCoords, Angle.Zero);
            }

            e.DeleteEntity(home.Grid);
            sector.Rescue();
            Assert.That(retirement.IsPending(surface), Is.True);
            Assert.That(sector.Created, Is.False);
            Assert.That(sector.Loading, Is.False);
            Assert.That(sector.Surface, Is.Null);
        });
        await PoolManager.WaitUntil(pair.Server, () => !e.EntityExists(surface), 600);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LostFirstLandingsRetryOnePerIntervalAfterVisitorsLeave()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var retirement = e.System<StagedMapDeletionSystem>();
        EntityUid first = default, second = default;
        await pair.Server.WaitAssertion(() =>
        {
            var a = AbandonWithVisitor(e);
            var b = AbandonWithVisitor(e);
            first = a.Surface;
            second = b.Surface;
            var transforms = e.System<SharedTransformSystem>();
            transforms.SetCoordinates(b.Visitor, home.GridCoords);
            a.Sector.Retry();
            Assert.That(a.Sector.Deferred, Is.EqualTo(2), "The first visitor must not consume the next planet's turn.");
            Assert.That(retirement.IsPending(first), Is.False);
            Assert.That(retirement.IsPending(second), Is.False);

            transforms.SetCoordinates(a.Visitor, home.GridCoords);
            a.Sector.Retry();
            Assert.That(a.Sector.Deferred, Is.EqualTo(1));
            Assert.That(retirement.IsPending(first), Is.False);
            Assert.That(retirement.IsPending(second), Is.True);
            Assert.That(b.Sector.Created, Is.False);
            a.Sector.Retry();
            Assert.That(a.Sector.Deferred, Is.Zero);
            Assert.That(retirement.IsPending(first), Is.True);
            Assert.That(a.Sector.Created, Is.False);
            Assert.That(e.EntityExists(a.Visitor) && e.EntityExists(b.Visitor), Is.True);
        });
        await PoolManager.WaitUntil(pair.Server, () => !e.EntityExists(first) && !e.EntityExists(second), 600);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LostFirstLandingWithdrawsOnArrivalRetentionManualDeletionOrRoundReset()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var retirement = e.System<StagedMapDeletionSystem>();
        await pair.Server.WaitAssertion(() =>
        {
            var transforms = e.System<SharedTransformSystem>();
            var arrival = AbandonWithVisitor(e);
            transforms.SetCoordinates(arrival.Visitor, home.GridCoords);
            e.EnsureComponent<ShuttleComponent>(home.Grid);
            var landed = new FTLCompletedEvent(home.Grid, arrival.Surface);
            e.EventBus.RaiseLocalEvent(home.Grid.Owner, ref landed, true);
            Assert.That(e.GetComponent<SalvageExpeditionComponent>(arrival.Surface).Stage, Is.EqualTo(ExpeditionStage.Running));
            Assert.That(arrival.Sector.Deferred, Is.Zero);
            arrival.Sector.Retry();
            Assert.That(arrival.Sector.Created, Is.True);
            Assert.That(retirement.IsPending(arrival.Surface), Is.False);

            var retained = AbandonWithVisitor(e);
            transforms.SetCoordinates(retained.Visitor, home.GridCoords);
            Assert.That(e.System<SectorExpeditionSystem>().RetainSectorPlanet(retained.Surface), Is.True);
            Assert.That(retained.Sector.Deferred, Is.Zero);
            retained.Sector.Retry();
            Assert.That(retained.Sector.Created, Is.True);
            Assert.That(retirement.IsPending(retained.Surface), Is.False);

            var missing = AbandonWithVisitor(e);
            transforms.SetCoordinates(missing.Visitor, home.GridCoords);
            e.DeleteEntity(missing.Surface);
            Assert.That(missing.Sector.Deferred, Is.Zero);
            missing.Sector.Retry();
            Assert.That(missing.Sector.Created, Is.True, "Manual deletion must preserve the missing-snapshot guard.");
            Assert.That(missing.Sector.Surface, Is.Null);

            var reset = AbandonWithVisitor(e);
            transforms.SetCoordinates(reset.Visitor, home.GridCoords);
            for (var i = 0; i < 2; i++)
            {
                e.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                Assert.That(reset.Sector.Deferred, Is.Zero);
                reset.Sector.Retry();
                Assert.That(retirement.IsPending(reset.Surface), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }

    private static (Generation Sector, EntityUid Surface, EntityUid Visitor) AbandonWithVisitor(IEntityManager e)
    {
        var maps = e.System<SharedMapSystem>();
        var home = maps.CreateMap(out var id, runMapInit: true);
        var ship = maps.CreateGridEntity(id).Owner;
        var sector = new Generation(e, ship, home, new EntityCoordinates(ship, 0, 0));
        var before = sector.Deferred;
        var request = Request();
        sector.Install();
        sector.Start(request);
        var surface = sector.Publish(request);
        sector.Result(request, true);
        var visitor = e.SpawnEntity("MobHuman", new EntityCoordinates(surface, 0, 0));
        var minds = e.System<MindSystem>();
        minds.TransferTo(minds.CreateMind(null), visitor);
        e.DeleteEntity(ship);
        sector.Rescue();
        Assert.That(sector.Deferred, Is.EqualTo(before + 1));
        Assert.That(sector.Created, Is.True);
        Assert.That(e.System<StagedMapDeletionSystem>().IsPending(surface), Is.False);
        return (sector, surface, visitor);
    }

    [Test]
    public async Task IdleOrbitsKeepOwnedShipsAndProtectedCargoReachableWithOneProtectionScan()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        var ship = await pair.CreateTestMap();
        var cargo = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var sectors = e.System<SectorExpeditionSystem>();
        var deletion = e.System<StagedMapDeletionSystem>();
        var maps = e.System<SharedMapSystem>();
        var type = typeof(SectorExpeditionSystem);
        var orbits = (IDictionary) type.GetField("_orbits", Flags)!.GetValue(sectors)!;
        EntityUid emptyA = default, emptyB = default, item = default;

        void Register(string key, EntityUid map)
        {
            var orbitType = type.GetNestedType("Orbit", Flags)!;
            var orbit = Activator.CreateInstance(orbitType, true)!;
            orbitType.GetField("Map", Flags)!.SetValue(orbit, map);
            orbitType.GetField("Sector", Flags)!.SetValue(orbit, key);
            orbits.Add(key, orbit);
            e.EnsureComponent<SectorExpeditionMapComponent>(map).Sector = key;
            e.EnsureComponent<FTLDestinationComponent>(map);
        }

        void Sweep()
        {
            var scans = deletion.ProtectionScans;
            type.GetMethod("UnloadEmptyOrbits", Flags)!.Invoke(sectors, null);
            Assert.That(deletion.ProtectionScans - scans, Is.EqualTo(1));
        }

        await pair.Server.WaitAssertion(() =>
        {
            emptyA = maps.CreateMap(out _);
            emptyB = maps.CreateMap(out _);
            Register("a", emptyA);
            Register("owner", ship.MapUid);
            Register("b", emptyB);
            Register("cargo", cargo.MapUid);
            e.EnsureComponent<ShipOwnershipComponent>(ship.Grid).OwnerUserId = new(Guid.NewGuid());
            item = e.SpawnAttachedTo("Crowbar", cargo.GridCoords);
            e.EnsureComponent<CargoProtectionComponent>(item);

            Sweep();
            Assert.That(deletion.IsPending(emptyA) && deletion.IsPending(emptyB), Is.True);
            Assert.That(orbits.Contains("a") || orbits.Contains("b"), Is.False);
            foreach (var (key, map) in new[] { ("owner", ship.MapUid), ("cargo", cargo.MapUid) })
            {
                Assert.That(deletion.IsPending(map), Is.False);
                Assert.That(maps.IsPaused(map), Is.False);
                Assert.That(e.GetComponent<FTLDestinationComponent>(map).Enabled, Is.True);
                Assert.That(orbits.Contains(key), Is.True);
                Assert.That(type.GetMethod("GetOrbit", Flags)!.Invoke(sectors, [key, key]), Is.SameAs(orbits[key]));
            }

            var transform = e.System<SharedTransformSystem>();
            transform.SetCoordinates(ship.Grid, new EntityCoordinates(home.MapUid, 10, 0));
            transform.SetCoordinates(cargo.Grid, new EntityCoordinates(home.MapUid, 20, 0));
            Sweep();
            Assert.That(deletion.IsPending(ship.MapUid) && deletion.IsPending(cargo.MapUid), Is.True);
            Assert.That(orbits.Contains("owner") || orbits.Contains("cargo"), Is.False);
        });
        await PoolManager.WaitUntil(pair.Server, () =>
            !e.EntityExists(emptyA) && !e.EntityExists(emptyB) &&
            !e.EntityExists(ship.MapUid) && !e.EntityExists(cargo.MapUid), 600);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(e.GetComponent<TransformComponent>(ship.Grid).MapUid, Is.EqualTo(home.MapUid));
            Assert.That(e.GetComponent<TransformComponent>(item).MapUid, Is.EqualTo(home.MapUid));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PartialPlanetGarbageSurvivesRestartNoticeOnlyUntilSuccessfulFlush()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var sectors = e.System<SectorExpeditionSystem>();
            var type = typeof(SectorExpeditionSystem);
            var pending = (Queue<IEnumerator<EntityUid>>) type.GetField("_planetGarbage", Flags)!.GetValue(sectors)!;
            var unloading = (HashSet<EntityUid>) type.GetField("_unloadingPlanets", Flags)!.GetValue(sectors)!;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var map = e.System<SharedMapSystem>().CreateMap(out _);
                var child = e.SpawnAttachedTo("Crowbar", new EntityCoordinates(map, 0, 0));
                var disposed = false;
                IEnumerable<EntityUid> PartialLoad()
                {
                    try
                    {
                        yield return map;
                        yield return child;
                    }
                    finally { disposed = true; }
                }

                var cursor = PartialLoad().GetEnumerator();
                Assert.That(cursor.MoveNext(), Is.True);
                pending.Enqueue(cursor);
                unloading.Add(map);
                e.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                Assert.That(disposed, Is.False);
                Assert.That(sectors.IsUnloadingSectorPlanet(map), Is.True);
                Assert.That(pending.Contains(cursor), Is.True);
                e.FlushEntities();
                Assert.That(disposed, Is.True);
                Assert.That(pending, Is.Empty);
                Assert.That(unloading, Is.Empty);
                Assert.That(e.EntityExists(child), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }

    private static SalvageMissionParams Request() => new()
    {
        Index = 1,
        MissionType = SalvageMissionType.Destruction,
        Difficulty = DifficultyRating.Minimal,
        Seed = 123,
    };

    // Seed only the voyage metadata. All events, closures, rescue and deletion run through the game.
    private sealed class Generation(IEntityManager e, EntityUid ship, EntityUid home, EntityCoordinates position)
    {
        private readonly object _trip = Activator.CreateInstance(typeof(SectorExpeditionSystem).GetNestedType("Trip", Flags)!, true)!;
        private SectorExpeditionSystem Sectors => e.System<SectorExpeditionSystem>();
        private (string, int) Key => (VoyageRouteModel.Home + "/" + home, 0);
        private T Field<T>(string name) => (T) typeof(SectorExpeditionSystem).GetField(name, Flags)!.GetValue(Sectors)!;
        private void Set(string name, object value) => _trip.GetType().GetField(name, Flags)!.SetValue(_trip, value);
        private HashSet<(string, int)> Launching => Field<HashSet<(string, int)>>("_planetLaunching");

        public int Deferred
        {
            get
            {
                var count = Field<IDictionary>("_deferredByMap").Count;
                Assert.That(Field<ICollection>("_deferredLandings").Count, Is.EqualTo(count));
                return count;
            }
        }

        public void Retry() => typeof(SectorExpeditionSystem).GetMethod("RetryDeferredLanding", Flags)!.Invoke(Sectors, null);
        public bool Loading => Launching.Contains(Key);
        public bool Created => Field<HashSet<(string, int)>>("_createdPlanets").Contains(Key);
        public EntityUid? Surface => Field<Dictionary<(string, int), EntityUid>>("_planetMaps").TryGetValue(Key, out var map)
            ? map : null;
        public SalvageExpeditionDataComponent Data => e.GetComponent<SalvageExpeditionDataComponent>(ship);

        public void Install()
        {
            var id = Guid.NewGuid();
            Set("Id", id);
            Set("Ship", ship);
            Set("HomeMap", home);
            Set("Home", position);
            Set("Name", "Test");
            Set("Sector", VoyageRouteModel.Home);
            Set("LocalPlanet", true);
            Set("Planet", 0);
            Field<IDictionary>("_trips").Add(ship, _trip);
            e.EnsureComponent<SectorExpeditionShipComponent>(ship).Trip = id;
            e.EnsureComponent<SalvageExpeditionDataComponent>(ship);
            e.EnsureComponent<ShuttleComponent>(ship);
        }

        public void Start(SalvageMissionParams request, bool generate = false)
        {
            Set("Phase", Enum.Parse(typeof(SectorExpeditionSystem).GetNestedType("Phase", Flags)!, "GeneratingPlanet"));
            Set("PendingGeneration", request);
            Assert.That(Launching.Add(Key), Is.True);
            if (generate)
            {
                var console = e.SpawnEntity("ComputerShuttle", position);
                Set("Console", console);
                e.System<SalvageSystem>().BeginSectorPlanet(ship, console, request);
                return;
            }
            Data.ActiveMission = request.Index;
            Data.Missions[request.Index] = request;
        }

        public EntityUid MakeMap(SalvageMissionParams request)
        {
            var map = e.System<SharedMapSystem>().CreateMap(out _);
            var mission = e.AddComponent<SalvageExpeditionComponent>(map);
            mission.Station = ship;
            mission.MissionParams = request;
            return map;
        }

        public EntityUid Publish(SalvageMissionParams request)
        {
            var map = MakeMap(request);
            e.EventBus.RaiseLocalEvent(ship, new SectorPlanetGeneratedEvent(ship, map, request.Index));
            Assert.That(Surface, Is.EqualTo(map));
            return map;
        }

        public void Result(SalvageMissionParams request, bool success) =>
            e.EventBus.RaiseLocalEvent(ship,
                new ExpeditionSpawnCompleteEvent(ship, success, request.Index) { Generation = request });

        public void Rescue() => typeof(SectorExpeditionSystem).GetMethod("RescueDestroyedShip", Flags)!.Invoke(Sectors, [_trip]);
    }
}
