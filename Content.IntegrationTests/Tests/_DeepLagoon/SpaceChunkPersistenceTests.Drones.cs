using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Server._Mono.Spawning;
using Content.Server.Power.EntitySystems;
using Content.Server.Spawners.Components;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Power.Components;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Containers;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    private static EntityUid CreateDroneCell(Harness pair, SpaceMap map, string source)
    {
        var em = pair.Server.EntMan;
        var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
        if (!prototypes.HasIndex<EntityPrototype>("DLDroneNestedTableTest"))
        {
            prototypes.LoadString("""
                - type: noiseChannel
                  id: DLDroneSinglePointDensityTest
                  outputMultiplier: 0
                  minimum: 256
                - type: entity
                  id: DLDroneRandomTest
                  parent: MarkerBase
                  components:
                  - type: RandomSpawner
                    prototypes: [SpawnDroneMote]
                    offset: 0
                - type: entity
                  id: DLDroneNestedTableTest
                  parent: MarkerBase
                  components:
                  - type: EntityTableSpawner
                    offset: 0
                    table: !type:AllSelector
                      children:
                      - id: DLDroneRandomTest
                - type: entity
                  id: DLDroneMultipleOutputsTest
                  parent: MarkerBase
                  components:
                  - type: EntityTableSpawner
                    offset: 0
                    table: !type:AllSelector
                      children:
                      - id: SpawnDroneMote
                      - id: SpawnDroneMote
                - type: entity
                  id: DLDroneEmptyRollTest
                  parent: MarkerBase
                  components:
                  - type: RandomSpawner
                    chance: 0
                    prototypes: [SpawnDroneMote]
                """);
            prototypes.ResolveResults();
        }
        var chunkProto = "DLDroneCellTest" + source;
        if (!prototypes.HasIndex<EntityPrototype>(chunkProto))
        {
            prototypes.LoadString($"""
                - type: entity
                  id: {chunkProto}
                  parent: WorldChunk
                  components:
                  - type: DebrisFeaturePlacerController
                    densityNoiseChannel: DLDroneSinglePointDensityTest
                    randomCancelChance: 0
                    safetyZoneRadius: 0
                  - type: SimpleDebrisSelector
                    debrisTable:
                    - id: {source}
                """);
            prototypes.ResolveResults();
        }
        em.DeleteEntity(map.Grid);
        var world = em.AddComponent<WorldControllerComponent>(map.MapUid);
#pragma warning disable RA0002
        world.ChunkProto = chunkProto;
#pragma warning restore RA0002
        var chunk = em.System<WorldControllerSystem>().GetOrCreateChunk(Vector2i.Zero, map.MapUid)!.Value;
        em.AddComponent<LoadedChunkComponent>(chunk);
        return chunk;
    }

    private static HashSet<EntityUid> DroneGrids(IEntityManager em, EntityUid map)
    {
        var result = new HashSet<EntityUid>();
        var query = em.AllEntityQueryEnumerator<NpcDroneCleanupComponent, MapGridComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out _, out var transform))
            if (transform.MapUid == map) result.Add(uid);
        return result;
    }

    private static List<EntityUid> DroneGraph(IEntityManager em, EntityUid root)
    {
        var result = new List<EntityUid>();
        var pending = new Stack<EntityUid>();
        pending.Push(root);
        while (pending.TryPop(out var uid))
        {
            result.Add(uid);
            var children = em.GetComponent<TransformComponent>(uid).ChildEnumerator;
            while (children.MoveNext(out var child)) pending.Push(child);
        }
        return result;
    }

    private static void PauseDrone(IEntityManager em, EntityUid root)
    {
        foreach (var uid in DroneGraph(em, root))
            em.System<MetaDataSystem>().SetEntityPaused(uid, true);
    }

    private static void ReloadDroneCell(IEntityManager em, EntityUid chunk)
    {
        if (em.HasComponent<LoadedChunkComponent>(chunk)) em.RemoveComponent<LoadedChunkComponent>(chunk);
        em.AddComponent<LoadedChunkComponent>(chunk);
    }

    [TestCase("SpawnDroneQuake", 1)]
    [TestCase("MonoDroneSpawnerT0", 1)]
    [TestCase("MonoDroneSpawnerT1", 1)]
    [TestCase("MonoDroneSpawnerT2Inner", 1)]
    [TestCase("MonoDroneSpawnerT2Middle", 1)]
    [TestCase("MonoDroneSpawnerT2Far", 1)]
    [TestCase("DLDroneNestedTableTest", 1)]
    [TestCase("DLDroneMultipleOutputsTest", 2)]
    [TestCase("DLDroneEmptyRollTest", 0)]
    public async Task WorldgenDroneMarkersOwnTheirActualResultsWithoutDuplicateVisits(string source, int expected)
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap(); var em = pair.Server.EntMan;
        EntityUid chunk = default;
        HashSet<EntityUid> originals = null;
        await pair.Server.WaitAssertion(() =>
        {
            chunk = CreateDroneCell(pair, map, source);
            originals = DroneGrids(em, map.MapUid);
            Assert.That(originals, Has.Count.EqualTo(expected));
            var placer = em.GetComponent<DebrisFeaturePlacerControllerComponent>(chunk);
            Assert.That(placer.OwnedDebris.Values.Select(uid => uid!.Value), Is.EquivalentTo(originals));
            foreach (var uid in originals)
            {
                var owner = em.GetComponent<OwnedDebrisComponent>(uid);
                Assert.That(owner.OwningController, Is.EqualTo(chunk));
                Assert.That(placer.OwnedDebris[owner.LastKey], Is.EqualTo(uid));
                PauseDrone(em, uid);
            }
        });
        await pair.RunTicksSync(2); // Disposable markers finish their normal queued deletion.
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.Count<GridSpawnerComponent>(), Is.Zero, "Worldgen must not retain the grid-loading marker.");
            Assert.That(em.Count<RandomSpawnerComponent>(), Is.Zero);
            Assert.That(em.Count<EntityTableSpawnerComponent>(), Is.Zero);
            for (var visit = 0; visit < 2; visit++) ReloadDroneCell(em, chunk);
            Assert.That(DroneGrids(em, map.MapUid), Is.EquivalentTo(originals));
            Assert.That(em.GetComponent<DebrisFeaturePlacerControllerComponent>(chunk).OwnedDebris.Values
                .Select(uid => uid!.Value), Is.EquivalentTo(originals));
        });
        await Finish(pair, disk);
    }

    [TestCase("SpawnDroneQuake")]
    [TestCase("DLDroneNestedTableTest")]
    public async Task WorldgenDroneStateSurvivesColdRoundTripsWithoutRerolling(string source)
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap(); var em = pair.Server.EntMan;
        EntityUid chunk = default, original = default;
        int coreCount = 0;
        await pair.Server.WaitAssertion(() =>
        {
            chunk = CreateDroneCell(pair, map, source);
            original = DroneGrids(em, map.MapUid).Single();
            var graph = DroneGraph(em, original);
            var wall = graph.First(uid => em.HasComponent<DamageableComponent>(uid) &&
                em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID.StartsWith("Wall", StringComparison.Ordinal) == true);
            em.System<DamageableSystem>().TryChangeDamage(wall,
                new DamageSpecifier { DamageDict = new() { ["Blunt"] = 7 } }, ignoreResistances: true);
            Assert.That(em.GetComponent<DamageableComponent>(wall).Damage.DamageDict["Blunt"].Float(), Is.EqualTo(7),
                "The fixture must damage the original wall before testing persistence.");
            em.System<MetaDataSystem>().SetEntityName(wall, "DL-drone-damaged-wall");
            em.System<MetaDataSystem>().SetEntityName(original, "DL-drone-saved-grid");
            coreCount = em.GetComponent<NpcDroneCleanupComponent>(original).Cores.Count;
            Assert.That(coreCount, Is.GreaterThan(0));
            var coords = new EntityCoordinates(original, Vector2.Zero);
            var bag = em.SpawnEntity("ClothingBackpack", coords);
            em.System<MetaDataSystem>().SetEntityName(bag, "DL-drone-saved-bag");
            var steel = em.SpawnEntity("SheetSteel", coords);
            em.System<SharedStackSystem>().SetCount(steel, 17);
            Assert.That(em.System<SharedContainerSystem>().Insert(steel, em.GetComponent<StorageComponent>(bag).Container), Is.True);
            var cell = em.SpawnEntity("PowerCellHigh", coords);
            em.System<BatterySystem>().SetCharge(cell, 123);
            em.System<MetaDataSystem>().SetEntityName(cell, "DL-drone-saved-cell");
            PauseDrone(em, original); // An active, moving drone stays resident; freeze only the fixture.
        });
        for (var cycle = 0; cycle < 2; cycle++)
        {
            await pair.Server.WaitAssertion(() =>
            {
                if (em.HasComponent<LoadedChunkComponent>(chunk)) em.RemoveComponent<LoadedChunkComponent>(chunk);
                ExpireIdle(em);
            });
            await Pump(pair, () => !em.EntityExists(original) && em.System<SpaceChunkSystem>().SleepingRegions == 1);
            await pair.Server.WaitAssertion(() => em.AddComponent<LoadedChunkComponent>(chunk));
            await Pump(pair, () => em.System<SpaceChunkSystem>().SleepingRegions == 0);
            await pair.Server.WaitAssertion(() =>
            {
                var restored = DroneGrids(em, map.MapUid).Single();
                Assert.That(restored, Is.Not.EqualTo(original));
                Assert.That(em.GetComponent<MetaDataComponent>(restored).EntityName, Is.EqualTo("DL-drone-saved-grid"));
                Assert.That(em.GetComponent<OwnedDebrisComponent>(restored).OwningController, Is.EqualTo(chunk));
                var drone = em.GetComponent<NpcDroneCleanupComponent>(restored);
                Assert.That(drone.Cores.Count, Is.EqualTo(coreCount));
                Assert.That(drone.Cores.All(uid => em.EntityExists(uid) && em.GetComponent<TransformComponent>(uid).GridUid == restored), Is.True);
                Assert.That(drone.Defeated, Is.False);
                Assert.That(em.GetComponent<DamageableComponent>(Named(em, "DL-drone-damaged-wall")).Damage.DamageDict["Blunt"].Float(), Is.EqualTo(7));
                Assert.That(em.GetComponent<DamageableComponent>(Named(em, "DL-drone-damaged-wall")).TotalDamage.Float(), Is.EqualTo(7));
                Assert.That(em.GetComponent<BatteryComponent>(Named(em, "DL-drone-saved-cell")).CurrentCharge, Is.EqualTo(123));
                var contents = em.GetComponent<StorageComponent>(Named(em, "DL-drone-saved-bag")).Container.ContainedEntities;
                Assert.That(contents.Count, Is.EqualTo(1));
                Assert.That(em.GetComponent<StackComponent>(contents.Single()).Count, Is.EqualTo(17));
                ReloadDroneCell(em, chunk);
                Assert.That(DroneGrids(em, map.MapUid), Is.EquivalentTo(new[] { restored }));
                original = restored;
            });
        }
        await Finish(pair, disk);
    }

    [Test]
    public async Task GridSpawnerOutsideWorldgenKeepsItsNormalMarkerLifecycle()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap(); var em = pair.Server.EntMan;
        EntityUid marker = default, drone = default;
        await pair.Server.WaitAssertion(() =>
        {
            em.DeleteEntity(map.Grid);
            marker = em.SpawnEntity("SpawnDroneMote", new EntityCoordinates(map.MapUid, Vector2.Zero));
            drone = em.GetComponent<GridSpawnerComponent>(marker).SpawnedGrid!.Value;
            Assert.That(em.HasComponent<OwnedDebrisComponent>(drone), Is.False);
            PauseDrone(em, drone);
        });
        await pair.RunTicksSync(2);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.EntityExists(marker), Is.True);
            Assert.That(DroneGrids(em, map.MapUid), Is.EquivalentTo(new[] { drone }));
            Assert.That(em.HasComponent<OwnedDebrisComponent>(drone), Is.False);
        });
        await Finish(pair, disk);
    }

    [Test]
    public async Task DefeatedWorldgenDroneDoesNotRegainItsAiAfterColdReload()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap(); var em = pair.Server.EntMan;
        EntityUid chunk = default, original = default;
        await pair.Server.WaitAssertion(() =>
        {
            chunk = CreateDroneCell(pair, map, "DLDroneNestedTableTest");
            original = DroneGrids(em, map.MapUid).Single();
            var drone = em.GetComponent<NpcDroneCleanupComponent>(original);
            Assert.That(drone.Cores, Is.Not.Empty);
            foreach (var core in drone.Cores.ToArray()) em.DeleteEntity(core);
            Assert.That(drone.Defeated, Is.True);
            PauseDrone(em, original);
            em.RemoveComponent<LoadedChunkComponent>(chunk);
            ExpireIdle(em);
        });
        await Pump(pair, () => !em.EntityExists(original) && em.System<SpaceChunkSystem>().SleepingRegions == 1);
        await pair.Server.WaitAssertion(() => em.AddComponent<LoadedChunkComponent>(chunk));
        await Pump(pair, () => em.System<SpaceChunkSystem>().SleepingRegions == 0);
        await pair.Server.WaitAssertion(() =>
        {
            var restored = DroneGrids(em, map.MapUid).Single();
            var drone = em.GetComponent<NpcDroneCleanupComponent>(restored);
            Assert.That(drone.Defeated, Is.True);
            Assert.That(drone.Cores, Is.Empty);
            Assert.That(em.GetComponent<AgeCleanupComponent>(restored).Kind, Is.EqualTo(AgeCleanupKind.DefeatedDrone));
            ReloadDroneCell(em, chunk);
            Assert.That(DroneGrids(em, map.MapUid), Is.EquivalentTo(new[] { restored }));
        });
        await Finish(pair, disk);
    }

    [Test]
    public async Task WorldgenDroneCleanupAllowsANewRollOnNextLoad()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap(); var em = pair.Server.EntMan;
        EntityUid chunk = default, original = default;
        await pair.Server.WaitAssertion(() =>
        {
            chunk = CreateDroneCell(pair, map, "DLDroneNestedTableTest");
            original = DroneGrids(em, map.MapUid).Single();
            em.RemoveComponent<LoadedChunkComponent>(chunk);
            var retired = em.System<SharedMapSystem>().CreateMap(out var id);
            em.System<SharedMapSystem>().SetPaused(id, true);
            em.System<SharedTransformSystem>().SetCoordinates(original, new EntityCoordinates(retired, Vector2.Zero));
            em.System<Content.Server._DeepLagoon.Performance.StagedMapDeletionSystem>().Queue(retired);
        });
        await Pump(pair, () => !em.EntityExists(original));
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<DebrisFeaturePlacerControllerComponent>(chunk).OwnedDebris, Is.Empty);
            ReloadDroneCell(em, chunk);
            var replacement = DroneGrids(em, map.MapUid).Single();
            Assert.That(replacement, Is.Not.EqualTo(original));
            Assert.That(em.GetComponent<DebrisFeaturePlacerControllerComponent>(chunk).OwnedDebris.Values.Single(), Is.EqualTo(replacement));
        });
        await Finish(pair, disk);
    }
}
