using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.DigitalCamera;
using Content.Server._DeepLagoon.GuardTurret;
using Content.Server._DeepLagoon.Reserved;
using Content.Server._DeepLagoon.SpaceEnvironment;
using Content.Server._NF.CryoSleep;
using Content.Server._NF.GameRule;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Cargo.Components;
using Content.Server.Doors.Systems;
using Content.Server.GameTicking;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Spawners.Components;
using Content.Server.Station.Systems;
using Content.Shared.Atmos;
using Content.Shared.Bed.Cryostorage;
using Content.Shared.Cargo.Components;
using Content.Shared.DeviceLinking;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Medical.Cryogenics;
using Content.Shared.Physics;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ReservedStationTests
{
    [Test]
    public async Task ReceptionControlsEachEntranceIndependentlyAndClinicHasPower()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            Connected = false,
            DummyTicker = true,
        });
        var em = pair.Server.EntMan;
        EntityUid map = default, grid = default, operatorMob = default;
        var switches = new Dictionary<int, EntityUid>();
        var gates = new Dictionary<int, EntityUid>();
        var staffWall = false;
        await pair.Server.WaitAssertion(() =>
        {
            var proto = pair.Server.ResolveDependency<IPrototypeManager>().Index<GameMapPrototype>(new ProtoId<GameMapPrototype>("DLReserved"));
            map = em.System<SharedMapSystem>().CreateMap(out var id, runMapInit: true);
            grid = em.System<GameTicker>().MergeGameMap(proto, id).Single();
            operatorMob = em.SpawnAttachedTo("MobHuman", new EntityCoordinates(grid, 6.5f, -2.5f));
            var clinic = new Dictionary<string, EntityUid>();
            var query = em.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out var transform, out var meta))
            {
                if (transform.ParentUid != grid || meta.EntityPrototype == null)
                    continue;

                var p = transform.LocalPosition;
                var cell = ((int) MathF.Floor(p.X), (int) MathF.Floor(p.Y));
                switch (meta.EntityPrototype.ID)
                {
                    case "SignalSwitch" when cell is (7, -1) or (5, -6):
                        switches.Add(cell.Item2, uid);
                        break;
                    case "N14BlastDoorExteriorIndestructible" when cell.Item1 == 9:
                        gates.Add(cell.Item2, uid);
                        break;
                    case "WallReinforcedOutpost" when cell == (4, -13):
                        staffWall = true;
                        break;
                    case "ComputerCloningConsole" or "MedicalScanner" or "CloningPod":
                        clinic.Add(meta.EntityPrototype.ID, uid);
                        break;
                }
            }

            var links = em.System<SharedDeviceLinkSystem>();
            foreach (var target in new[] { "MedicalScanner", "CloningPod" })
                Assert.That(links.GetLinks(clinic["ComputerCloningConsole"], clinic[target])
                    .Contains((target + "Sender", target + "Receiver")), Is.True, target);

            var air = em.System<AtmosphereSystem>().GetTileMixture(grid, map, new Vector2i(-8, 2));
            Assert.That(air?.Pressure, Is.EqualTo(Atmospherics.OneAtmosphere).Within(0.1));
            Assert.That(gates.Keys, Is.EquivalentTo(new[] { 1, 2, 3, -8, -9, -10 }));
            Assert.That(staffWall, Is.True);
        });

        void CheckEntrances(bool north, bool south)
        {
            foreach (var (y, uid) in gates)
            {
                var open = y > 0 ? north : south;
                Assert.That(em.GetComponent<DoorComponent>(uid).State, Is.EqualTo(open ? DoorState.Open : DoorState.Closed), $"Gate at Y={y}");
            }
        }

        await pair.Server.WaitAssertion(() => CheckEntrances(false, false));
        foreach (var (y, north, south) in new[] { (-1, true, false), (-6, true, true), (-1, false, true), (-6, false, false) })
        {
            await pair.Server.WaitAssertion(() =>
            {
                var button = switches[y];
                em.EventBus.RaiseLocalEvent(button, new ActivateInWorldEvent(operatorMob, button, true));
            });
            await pair.RunTicksSync(60);
            await pair.Server.WaitAssertion(() => CheckEntrances(north, south));
        }

        await pair.Server.WaitAssertion(() =>
        {
            var receivers = em.EntityQueryEnumerator<ApcPowerReceiverComponent, TransformComponent>();
            while (receivers.MoveNext(out var uid, out var receiver, out var transform))
            {
                var p = transform.LocalPosition;
                if (transform.ParentUid == grid && p.X is >= 49 and < 63 && p.Y is >= -9 and < 6)
                    Assert.That(receiver.Powered, Is.True, $"{em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID} at {p}");
            }
            em.DeleteEntity(em.GetComponent<StationMemberComponent>(grid).Station);
            em.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RestroomButtonsBoltOnlyTheirOwnDoorsAndStallsStayPressurized()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            Connected = false,
            DummyTicker = true,
        });
        var em = pair.Server.EntMan;
        EntityUid map = default, grid = default;
        var rows = new[] { -12, -14, -16 };
        var buttons = new Dictionary<int, EntityUid>();
        var doors = new Dictionary<int, EntityUid>();
        var users = new Dictionary<int, EntityUid>();

        void CheckPressure()
        {
            var atmos = em.System<AtmosphereSystem>();
            foreach (var y in rows)
            {
                var air = atmos.GetTileMixture(grid, map, new Vector2i(13, y));
                Assert.That(air?.Pressure, Is.EqualTo(Atmospherics.OneAtmosphere).Within(0.35), $"Stall at Y={y}");
            }
        }

        await pair.Server.WaitAssertion(() =>
        {
            (map, grid) = LoadHotel(em, pair.Server.ResolveDependency<IPrototypeManager>(), false);
            var query = em.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out var transform, out var meta))
            {
                if (transform.ParentUid != grid)
                    continue;

                var tile = transform.LocalPosition.Floored();
                // Each button is mounted on the wall just south of its stall.
                if (meta.EntityPrototype?.ID == "SignalButton" && tile.X == 13 && rows.Contains(tile.Y + 1))
                    buttons.Add(tile.Y + 1, uid);
                if (meta.EntityPrototype?.ID == "Airlock" && tile.X == 14 && rows.Contains(tile.Y))
                    doors.Add(tile.Y, uid);
            }

            Assert.That(buttons.Keys, Is.EquivalentTo(rows));
            Assert.That(doors.Keys, Is.EquivalentTo(rows));
            var links = em.System<SharedDeviceLinkSystem>();
            foreach (var y in rows)
            {
#pragma warning disable RA0002 // Check the entire set of mapped destinations, including unintended links.
                var targets = em.GetComponent<DeviceLinkSourceComponent>(buttons[y]).LinkedPorts.Keys;
#pragma warning restore RA0002
                Assert.That(targets, Is.EquivalentTo(new[] { doors[y] }));
                Assert.That(links.GetLinks(buttons[y], doors[y]).Contains(("Pressed", "DoorBolt")), Is.True);
            }
            CheckPressure();
            var doorway = em.System<AtmosphereSystem>().GetTileMixture(grid, map, new Vector2i(14, -12));
            Assert.That(doorway?.Pressure, Is.EqualTo(Atmospherics.OneAtmosphere).Within(0.35));
        });

        await pair.RunTicksSync(900);
        await pair.Server.WaitAssertion(() =>
        {
            CheckPressure();
            foreach (var y in rows)
                users[y] = em.SpawnAttachedTo("MobHuman", new EntityCoordinates(grid, 13.5f, y + 0.5f));
        });
        await pair.RunTicksSync(3);

        foreach (var y in rows)
        {
            foreach (var bolted in new[] { true, false })
            {
                await pair.Server.WaitAssertion(() =>
                    Assert.That(em.System<SharedInteractionSystem>().InteractionActivate(users[y], buttons[y]), Is.True));
                await pair.RunTicksSync(25);
                await pair.Server.WaitAssertion(() =>
                {
                    var system = em.System<DoorSystem>();
                    foreach (var row in rows)
                        Assert.That(system.IsBolted(doors[row]), Is.EqualTo(bolted && row == y), $"Button {y}, door {row}");
                    if (bolted)
                        Assert.That(system.TryOpen(doors[y], user: users[y], quiet: true), Is.False);
                });
            }
        }

        await pair.Server.WaitAssertion(() =>
        {
            foreach (var y in rows)
                Assert.That(em.System<DoorSystem>().TryOpen(doors[y], user: users[y], quiet: true), Is.True);
        });
        await pair.RunTicksSync(40);
        await pair.Server.WaitAssertion(() =>
        {
            CheckPressure();
            em.DeleteEntity(em.GetComponent<StationMemberComponent>(grid).Station);
            em.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task HotelJobsUseAssignedMarkersAndRespectCapacity(bool inRound)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            InLobby = inRound,
            DummyTicker = !inRound,
        });
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var (map, grid) = LoadHotel(em, prototypes, inRound);
            var station = em.GetComponent<StationMemberComponent>(grid).Station;
            AssertHotelSupply(em, station, grid);
            AssertCoverage(em, grid);
            var jobs = em.System<StationJobsSystem>();
            var spawning = em.System<StationSpawningSystem>();
            var capacities = new Dictionary<string, int>
            {
                ["DLReservedGuard"] = 3,
                ["DLReservedWorker"] = 4,
                ["DLReservedDoctor"] = 1,
                ["DLReservedManager"] = 1,
            };
            var initial = jobs.GetRoundStartJobs(station);
            Assert.That(initial.Keys.Select(job => job.Id), Is.EquivalentTo(capacities.Keys));
            Assert.That(jobs.GetAvailableJobs(station).Select(job => job.Id), Is.EquivalentTo(capacities.Keys));
            var staff = Enumerable.Range(5, 4).Select(x => new Vector2(x + 0.5f, -12.5f)).ToArray();
            var allowed = new Dictionary<string, Vector2[]>
            {
                ["DLReservedWorker"] = staff,
                ["DLReservedGuard"] = staff,
                ["DLReservedDoctor"] = [new Vector2(51.5f, -6.5f)],
                ["DLReservedManager"] = [new Vector2(74.5f, -1.5f)],
            };
            var markers = new List<(string, SpawnPointType, Vector2)>();
            var maps = em.System<SharedMapSystem>();
            var mapGrid = em.GetComponent<MapGridComponent>(grid);
            var expectedPods = staff.Select(p => p - Vector2.UnitY)
                .Append(new Vector2(50.5f, -6.5f)).Append(new Vector2(74.5f, -2.5f)).ToArray();
            Assert.That(OnGrid<ContainerSpawnPointComponent>(em, grid), Is.Empty);
            Assert.That(OnGrid<CryostorageComponent>(em, grid), Is.Empty);
            var pods = OnGrid<CryoSleepComponent>(em, grid);
            foreach (var pod in pods)
            {
                Assert.That(em.GetComponent<MetaDataComponent>(pod).EntityPrototype?.ID, Is.EqualTo("MachineCryoSleepPod"));
                Assert.That(em.GetComponent<TransformComponent>(pod).Anchored, Is.True);
            }

            var podPositions = pods.Select(uid => em.GetComponent<TransformComponent>(uid).LocalPosition);
            Assert.That(podPositions, Is.EquivalentTo(expectedPods));
            var medical = OnGrid<CryoPodComponent>(em, grid);
            Assert.That(medical.Select(uid => em.GetComponent<TransformComponent>(uid).LocalPosition),
                Is.EquivalentTo(new[] { new Vector2(53.5f, -4.5f), new Vector2(55.5f, -4.5f) }));

            foreach (var uid in OnGrid<SpawnPointComponent>(em, grid))
            {
                var point = em.GetComponent<SpawnPointComponent>(uid);
                var tr = em.GetComponent<TransformComponent>(uid);
                Assert.That(tr.ParentUid, Is.EqualTo(grid));
                Assert.That(point.Job, Is.Not.Null);
                var tile = maps.GetTileRef(grid, mapGrid, tr.Coordinates);
                Assert.That(tile.Tile.IsEmpty, Is.False);
                Assert.That(em.System<TurfSystem>().IsTileBlocked(tile, CollisionGroup.MobMask),
                    Is.False, $"Blocked spawn {tr.LocalPosition}");
                Assert.That(em.System<AtmosphereSystem>().GetTileMixture(grid, map, tile.GridIndices)?.Pressure,
                    Is.EqualTo(Atmospherics.OneAtmosphere).Within(1.0), $"Spawn pressure at {tr.LocalPosition}");
                Assert.That(expectedPods.Any(p => Vector2.DistanceSquared(p, tr.LocalPosition) == 1), Is.True);
                markers.Add((point.Job!.Value.Id, point.SpawnType, tr.LocalPosition));
            }

            // Both types must exist. The spawn system can otherwise fall back to the other type.
            var modes = new[] { SpawnPointType.Job, SpawnPointType.LateJoin };
            var expectedMarkers = from item in allowed
                                  from position in item.Value
                                  from mode in modes
                                  select (item.Key, mode, position);
            Assert.That(markers, Is.EquivalentTo(expectedMarkers.ToArray()));
            foreach (var (job, capacity) in capacities)
            {
                Assert.That(prototypes.Index<JobPrototype>(job).AlwaysUseSpawner, Is.False);
                Assert.That(initial[job], Is.EqualTo(capacity));
                Assert.That(jobs.TryGetJobSlot(station, job, out var available), Is.True);
                Assert.That(available, Is.EqualTo(capacity));
                var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human");
                void CheckArrival(SpawnPointType mode, SpawnPriorityPreference priority)
                {
                    var body = spawning.SpawnPlayerCharacterOnStation(station, job,
                        profile.WithSpawnPriorityPreference(priority), spawnPointType: mode);
                    Assert.That(body, Is.Not.Null, $"{job} at {priority} for {mode}");
                    var transform = em.GetComponent<TransformComponent>(body!.Value);
                    Assert.That(transform.ParentUid, Is.EqualTo(grid));
                    Assert.That(em.HasComponent<CryostorageContainedComponent>(body.Value), Is.False);
                    Assert.That(allowed[job], Does.Contain(transform.LocalPosition), $"{job} at {mode}");
                }

                // Verify the explicit marker path as well as the normal ticker request.
                CheckArrival(inRound ? SpawnPointType.LateJoin : SpawnPointType.Job, SpawnPriorityPreference.Cryosleep);
                for (var index = 0; index < capacity; index++)
                {
                    var priority = (SpawnPriorityPreference) ((index + (inRound ? 1 : 0)) % 4);
                    CheckArrival(SpawnPointType.Unset, priority);
                    Assert.That(jobs.TryAssignJob(station, job, new NetUserId(Guid.NewGuid())), Is.True);
                }

                Assert.That(jobs.TryAssignJob(station, job, new NetUserId(Guid.NewGuid())), Is.False);
            }

            Assert.That(jobs.GetAvailableJobs(station), Is.Empty);
            em.DeleteEntity(station);
            em.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ResearchConsoleSurvivesMapStartupAndCleanup(bool generatePoi)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            Connected = false,
            InLobby = generatePoi,
            DummyTicker = !generatePoi,
        });
        var em = pair.Server.EntMan;
        EntityUid map = default, grid = default, console = default, server = default;
        const string consoleId = "ComputerTabletopResearchAndDevelopment";
        const string serverId = "ResearchAndDevelopmentServer";
        void VerifyEquipment(EntityUid uid, string proto, int y)
        {
            Assert.That(em.EntityExists(uid), Is.True, proto);
            Assert.That(em.IsQueuedForDeletion(uid), Is.False, proto);
            Assert.That(em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID, Is.EqualTo(proto));
            var tr = em.GetComponent<TransformComponent>(uid);
            Assert.That(tr.Anchored, Is.True, proto);
            Assert.That(tr.ParentUid, Is.EqualTo(grid), proto);
            Assert.That(tr.LocalPosition, Is.EqualTo(new Vector2(5.5f, y + 0.5f)), proto);
        }

        await pair.Server.WaitAssertion(() =>
        {
            (map, grid) = LoadHotel(em, pair.Server.ResolveDependency<IPrototypeManager>(), generatePoi);
            var objects = em.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
            while (objects.MoveNext(out var uid, out var tr, out var md))
            {
                if (tr.ParentUid != grid)
                    continue;
                if (md.EntityPrototype?.ID == consoleId)
                {
                    Assert.That(console, Is.EqualTo(default(EntityUid)));
                    console = uid;
                }
                if (md.EntityPrototype?.ID == serverId)
                {
                    Assert.That(server, Is.EqualTo(default(EntityUid)));
                    server = uid;
                }
            }
            VerifyEquipment(console, consoleId, 6);
            VerifyEquipment(server, serverId, 7);
        });

        foreach (var (ticks, checkPower) in new[] { (5, false), (895, true) })
        {
            await pair.RunTicksSync(ticks);
            await pair.Server.WaitAssertion(() =>
            {
                VerifyEquipment(console, consoleId, 6);
                VerifyEquipment(server, serverId, 7);
                if (checkPower)
                {
                    Assert.That(em.GetComponent<ApcPowerReceiverComponent>(console).Powered, Is.True, consoleId);
                    Assert.That(em.GetComponent<ApcPowerReceiverComponent>(server).Powered, Is.True, serverId);
                }
            });
        }

        await pair.Server.WaitAssertion(() =>
        {
            em.DeleteEntity(em.GetComponent<StationMemberComponent>(grid).Station);
            em.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }

    private static (EntityUid Map, EntityUid Grid) LoadHotel(IEntityManager em, IPrototypeManager prototypes, bool inRound)
    {
        var ticker = em.System<GameTicker>();
        if (inRound)
        {
            ticker.SetGamePreset("sandbox");
            ticker.StartRound(force: true);
            Assert.That(ticker.CurrentPreset, Is.Not.Null);
        }
        Assert.That(ticker.RunLevel, Is.EqualTo(inRound ? GameRunLevel.InRound : GameRunLevel.PreRoundLobby));
        var gameMap = prototypes.Index<GameMapPrototype>(new ProtoId<GameMapPrototype>("DLReserved"));
        var poi = prototypes.Index<PointOfInterestPrototype>(gameMap.ID);
        Assert.That(poi.SpawnGroup, Is.EqualTo("Required"));
        Assert.That(poi.SpawnGamePreset, Is.Empty);
        Assert.That(poi.GridPath, Is.EqualTo(gameMap.MapPath));
        Assert.That(prototypes.EnumeratePrototypes<PointOfInterestPrototype>()
            .Count(p => p.GridPath == poi.GridPath), Is.EqualTo(1));
        Assert.That(gameMap.IsGrid, Is.True);

        var map = em.System<SharedMapSystem>().CreateMap(out var id, runMapInit: true);
        EntityUid grid;
        if (inRound)
        {
            em.System<PointOfInterestSystem>().GenerateRequireds(id, [poi], out var generated);
            Assert.That(generated, Has.Count.EqualTo(1));
            grid = generated.Single();
        }
        else
            grid = ticker.MergeGameMap(gameMap, id).Single();
        return (map, grid);
    }

    private static void AssertCoverage(IEntityManager em, EntityUid grid)
    {
        var center = em.System<SharedTransformSystem>().ToMapCoordinates(
            new EntityCoordinates(grid, em.GetComponent<MapGridComponent>(grid).LocalAABB.Center));
        var zones = em.System<GreenZoneSystem>();
        Assert.That(em.GetComponent<GreenZoneComponent>(grid).Radius, Is.EqualTo(1000f));
        Assert.That(zones.Contains(new MapCoordinates(center.Position + Vector2.UnitX * 999, center.MapId)), Is.True);
        Assert.That(zones.Contains(new MapCoordinates(center.Position + Vector2.UnitX * 1001, center.MapId)), Is.False);
        var radar = em.SpawnAttachedTo(null, new EntityCoordinates(grid, 64.5f, 0.5f));
        em.AddComponent<RadarConsoleComponent>(radar);
        var consoles = em.System<ShuttleConsoleSystem>();
        var zone = consoles.GetNavState(radar, new()).GreenZones.Single();
        Assert.That(zone.IsGreenZone, Is.True);
        Assert.That(zone.Range, Is.EqualTo(1000f));
        Assert.That(zone.Name, Is.Not.Empty);
        Assert.That(em.GetComponent<MetaDataComponent>(grid).EntityName, Does.Contain("Лагуна"));
        Assert.That(consoles.GetMapState(grid).Exclusions, Does.Contain(zone));
        var network = em.System<LagoonNetworkSystem>();
        Assert.That(em.GetComponent<LagoonNetworkStationComponent>(grid).GridOnly, Is.False);
        Assert.That(network.HasCoverage(radar), Is.True);
        var map = em.GetComponent<TransformComponent>(grid).MapUid!.Value;
        var probe = em.SpawnAttachedTo(null, new EntityCoordinates(map, center.Position + Vector2.UnitX * 9999));
        Assert.That(network.HasCoverage(probe), Is.True);
        em.System<SharedTransformSystem>().SetCoordinates(probe,
            new EntityCoordinates(map, center.Position + Vector2.UnitX * 10001));
        Assert.That(network.HasCoverage(probe), Is.False);
    }

    private static List<EntityUid> OnGrid<T>(IEntityManager em, EntityUid grid) where T : IComponent
    {
        var matches = new List<EntityUid>();
        var query = em.EntityQueryEnumerator<T, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var transform))
            if (transform.GridUid == grid)
                matches.Add(uid);
        return matches;
    }

    private static void AssertHotelSupply(IEntityManager em, EntityUid station, EntityUid grid)
    {
        Assert.That(em.HasComponent<DLReservedHotelGridComponent>(grid), Is.True);
        Assert.That(em.GetComponent<StationCargoOrderDatabaseComponent>(station).Capacity, Is.Positive);
        var pads = OnGrid<CargoTelepadComponent>(em, grid);
        var consoles = OnGrid<CargoOrderConsoleComponent>(em, grid);
        Assert.That(pads, Has.Count.EqualTo(2));
        Assert.That(consoles, Has.Count.EqualTo(2));
        var guards = OnGrid<GuardTurretComponent>(em, grid);
        Assert.That(guards, Has.Count.EqualTo(36));
        foreach (var guard in guards)
        {
            Assert.That(em.GetComponent<MetaDataComponent>(guard).EntityPrototype?.ID, Is.EqualTo("WeaponTurretDLGuardPOI"));
            Assert.That(em.GetComponent<GuardTurretComponent>(guard).Infinite, Is.True);
            Assert.That(em.GetComponent<TransformComponent>(guard).Anchored, Is.True);
        }
        var links = em.System<SharedDeviceLinkSystem>();
        foreach (var console in consoles)
        {
            Assert.That(em.GetComponent<MetaDataComponent>(console).EntityPrototype!.ID, Is.EqualTo("ComputerCargoOrders"));
            foreach (var pad in pads)
                Assert.That(links.GetLinks(console, pad).Contains(("OrderSender", "OrderReceiver")), Is.True);
        }
    }
}
