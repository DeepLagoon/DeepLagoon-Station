using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.SpaceChunks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task ReleasingChunkPauseHonorsDestinationMap(bool parked)
    {
        await using var harness = await StartHarness();
        var origin = await harness.CreateTestMap();
        var destination = await harness.CreateTestMap();
        var entities = harness.Server.EntMan;

        await harness.Server.WaitAssertion(() =>
        {
            var maps = entities.System<SharedMapSystem>();
            var transforms = entities.System<SharedTransformSystem>();
            var metadata = entities.System<MetaDataSystem>();
            var chunks = entities.System<SpaceChunkSystem>();
            var held = (Dictionary<EntityUid, (EntityUid Map, Box2 Bounds)>) typeof(SpaceChunkSystem)
                .GetField("_held", Private)!.GetValue(chunks)!;
            var wake = (Queue<EntityUid>) typeof(SpaceChunkSystem).GetField("_wake", Private)!.GetValue(chunks)!;
            var grid = origin.Grid.Owner;
            var looseItem = entities.SpawnEntity(null, new EntityCoordinates(origin.MapUid, Vector2.Zero));

            held.Add(grid, (origin.MapUid, default));
            metadata.SetEntityPaused(grid, true);
            maps.SetPaused(destination.MapId, parked);
            transforms.SetCoordinates(grid, new EntityCoordinates(destination.MapUid, Vector2.Zero));
            transforms.SetCoordinates(looseItem, new EntityCoordinates(destination.MapUid, Vector2.One));
            if (!parked)
                metadata.SetEntityPaused(looseItem, true);
            wake.Enqueue(looseItem);

            chunks.Update(0f);

            Assert.That(held.ContainsKey(grid), Is.False);
            Assert.That(wake.Contains(looseItem), Is.False);
            Assert.That(entities.IsPaused(grid), Is.EqualTo(parked));
            Assert.That(entities.IsPaused(looseItem), Is.EqualTo(parked));
        });
    }
}
