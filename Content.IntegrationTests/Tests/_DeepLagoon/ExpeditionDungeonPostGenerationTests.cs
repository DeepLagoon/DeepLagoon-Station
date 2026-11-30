#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Decals;
using Content.Server.Procedural;
using Content.Shared.Doors.Components;
using Content.Shared.Procedural;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ExpeditionDungeonPostGenerationTests
{
    [Test]
    public async Task InterleavedRoomCopiesKeepIndependentTileBuffers()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            maps.CreateMap(out var map);
            var first = maps.CreateGridEntity(map);
            var second = maps.CreateGridEntity(map);
            var reference = maps.CreateGridEntity(map);
            var transforms = entities.System<SharedTransformSystem>();
            transforms.SetCoordinates(second, new EntityCoordinates(entities.GetComponent<TransformComponent>(first).MapUid!.Value, 1000, 0));
            transforms.SetCoordinates(reference, new EntityCoordinates(entities.GetComponent<TransformComponent>(first).MapUid!.Value, 2000, 0));
            var room = pair.Server.ProtoMan.EnumeratePrototypes<DungeonRoomPrototype>()
                .OrderBy(r => r.Size.X * r.Size.Y).First(r => r.Size.X * r.Size.Y >= 16);
            var system = entities.System<DungeonSystem>();
            system.SpawnRoom(reference, reference.Comp, System.Numerics.Matrix3x2.Identity, room);
            using var a = system.SpawnRoomSteps(first, first.Comp, System.Numerics.Matrix3x2.Identity, room, tileBatchSize: 8).GetEnumerator();
            using var b = system.SpawnRoomSteps(second, second.Comp, System.Numerics.Matrix3x2.Identity, room, tileBatchSize: 8).GetEnumerator();
            var aDone = false;
            var bDone = false;
            var steps = 0;
            while (!aDone || !bDone)
            {
                if (!aDone) aDone = !a.MoveNext();
                if (!bDone) bDone = !b.MoveNext();
                Assert.That(++steps, Is.LessThan(10000), "Room copying must finish in bounded cooperative steps.");
            }
            Assert.That(steps, Is.GreaterThan(2), "A room larger than one tile batch must yield.");
            Dictionary<Vector2i, int> Tiles(Entity<MapGridComponent> grid) => maps.GetAllTiles(grid, grid.Comp)
                .Where(t => !t.Tile.IsEmpty).ToDictionary(t => t.GridIndices, t => t.Tile.TypeId);
            Assert.That(Tiles(first), Is.EquivalentTo(Tiles(reference)));
            Assert.That(Tiles(second), Is.EquivalentTo(Tiles(reference)));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("NFSalvageOutpost", 202611201)]
    [TestCase("NFMineshaft", 202611203)]
    public async Task NativeSeededDungeonBuildsItsJunctionsAndVisibleCorridorSkirting(string prototype, int seed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var em = pair.Server.EntMan;
        Entity<MapGridComponent> grid = default;
        Task<List<Dungeon>>? job = null;
        await pair.Server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            maps.CreateMap(out var mapId, runMapInit: true);
            grid = maps.CreateGridEntity(mapId);
            var config = pair.Server.ProtoMan.Index<DungeonConfigPrototype>(prototype);
            if (prototype == "NFSalvageOutpost")
                Assert.That(config.Data.SpawnGroups[DungeonDataKey.Junction].Id, Is.EqualTo("NFMiningAirlock"));
            else
                Assert.That(config.Data.Colors[DungeonDataKey.Decals], Is.EqualTo(
                    pair.Server.ProtoMan.Index<DungeonConfigPrototype>("NFCaveFactory").Data.Colors[DungeonDataKey.Decals]),
                    "The mine uses the existing opaque cave-factory corridor color.");

            // Only the dungeon's own seeded RNG is supplied; global gameplay RNG is left alone.
            job = em.System<DungeonSystem>().GenerateDungeonAsync(config, config.ID, grid.Owner, grid.Comp, Vector2i.Zero, seed);
        });

        for (var tick = 0; tick < 1800 && !job!.IsCompleted; tick++)
            await pair.RunTicksSync(1);

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(job!.IsCompleted, Is.True, "The native dungeon job must finish within the bounded test run.");
            Assert.That(em.System<DungeonSystem>().PendingDungeonJobs, Is.Zero,
                "Completed generation jobs must release their results and cancellation tokens before round end.");
            var dungeons = job.GetAwaiter().GetResult();
            Assert.That(dungeons, Is.Not.Empty);
            Assert.That(dungeons.Sum(d => d.Rooms.Count), Is.GreaterThan(0));
            Assert.That(dungeons.Sum(d => d.CorridorTiles.Count), Is.GreaterThan(0));
            var color = pair.Server.ProtoMan.Index<DungeonConfigPrototype>(prototype).Data.Colors[DungeonDataKey.Decals];
            var corridors = dungeons.SelectMany(d => d.CorridorTiles).ToHashSet();
            var roomTiles = dungeons.SelectMany(d => d.RoomTiles).ToHashSet();
            var roomEntrances = dungeons.SelectMany(d => d.Entrances).ToHashSet();

            var skirting = em.System<DecalSystem>().GetDecalsIntersecting(grid.Owner, grid.Comp.LocalAABB)
                .Select(entry => entry.Decal)
                .Where(decal => decal.Id.StartsWith("BrickTileWhite", StringComparison.Ordinal) &&
                                corridors.Contains(decal.Coordinates.Floored()) && decal.Color == color).ToArray();
            Assert.That(color.A, Is.GreaterThan(0f));
            Assert.That(skirting, Is.Not.Empty, "Post-generation must create visible colored corridor decals, not merely suppress its error.");

            if (prototype == "NFSalvageOutpost")
            {
                var junctionDoors = 0;
                var doors = em.EntityQueryEnumerator<DoorComponent, TransformComponent, MetaDataComponent>();
                while (doors.MoveNext(out _, out _, out var transform, out var metadata))
                {
                    var tile = transform.LocalPosition.Floored();
                    if (transform.GridUid == grid.Owner && metadata.EntityPrototype?.ID == "AirlockMiningGlassDungeon" &&
                        corridors.Contains(tile) && !roomTiles.Contains(tile) && !roomEntrances.Contains(tile))
                        junctionDoors++;
                }
                Assert.That(junctionDoors, Is.GreaterThan(0),
                    "The seeded outpost needs mining-glass junction doors in its corridors, outside prefab rooms/room entrances.");
            }
        });
        await pair.CleanReturnAsync();
    }
}
