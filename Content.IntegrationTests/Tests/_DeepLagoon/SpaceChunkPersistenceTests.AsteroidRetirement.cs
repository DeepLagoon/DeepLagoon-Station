using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Performance;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Server.Salvage;
using Content.Server.Salvage.Magnet;
using Content.Shared._DeepLagoon.SpaceEnvironment;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Salvage.Magnet;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    [Test]
    public async Task CompletedSpaceRetirementWaitsForLateChildrenAndThenClosesOnlyTheEmptyStage()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var em = pair.Server.EntMan;
        var stream = em.System<SpaceChunkSystem>();
        var deletion = em.System<StagedMapDeletionSystem>();
        var xforms = em.System<SharedTransformSystem>();
        var safe = await pair.CreateTestMap();
        var session = await pair.Server.AddDummySession();

        for (var cycle = 0; cycle < 2; cycle++)
        {
            var source = await pair.CreateTestMap();
            await pair.Server.WaitAssertion(() =>
            {
                em.EnsureComponent<SpaceEnvironmentComponent>(source.MapUid);
                ExpireIdle(em);
            });

            EntityUid staging = default, body = default, item = default;
            await Pump(pair, () =>
            {
                if (!em.TryGetComponent<TransformComponent>(source.Grid.Owner, out var grid) ||
                    grid.MapUid is not { } map || !stream.IsStagingMap(map))
                    return false;

                staging = map;
                var location = new EntityCoordinates(staging, new Vector2(30, 30));
                body = em.SpawnAttachedTo(null, location);
                item = em.SpawnAttachedTo("Crowbar", location);
                Assert.That(pair.Server.PlayerMan.SetAttachedEntity(session, body), Is.True);
                return true;
            });
            await Pump(pair, () => !em.EntityExists(source.Grid.Owner));
            await pair.RunTicksSync(3);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(stream.IsStagingMap(staging), Is.True);
                Assert.That(deletion.IsPending(staging), Is.False);
                Assert.That(session.AttachedEntity, Is.EqualTo(body));
                xforms.SetCoordinates(body, safe.GridCoords);
            });
            await pair.RunTicksSync(3);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<TransformComponent>(item).MapUid, Is.EqualTo(staging));
                Assert.That(deletion.IsPending(staging), Is.False);
                xforms.SetCoordinates(item, safe.GridCoords);
            });
            await Pump(pair, () => !em.EntityExists(staging) && !deletion.IsPending(staging));
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(stream.IsStagingMap(staging), Is.False);
                Assert.That(em.EntityExists(source.MapUid), Is.True);
                Assert.That(em.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(safe.MapUid));
                Assert.That(em.GetComponent<TransformComponent>(item).MapUid, Is.EqualTo(safe.MapUid));
                pair.Server.PlayerMan.SetAttachedEntity(session, null);
            });
        }

        await Finish(pair, disk);
    }

    [Test]
    public async Task RemovingMagnetDuringAsteroidGenerationRetiresOnlyItsPrivateMap()
    {
        await using var pair = await StartHarness();
        var em = pair.Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var salvage = em.System<SalvageSystem>();
        var deletion = em.System<StagedMapDeletionSystem>();
        var home = await pair.CreateTestMap();
        var session = await pair.Server.AddDummySession();

        for (var cycle = 0; cycle < 2; cycle++)
        {
            EntityUid staging = default, body = default, ship = default;
            Task generation = null;
            long completed = 0;
            await pair.Server.WaitAssertion(() =>
            {
                var owner = em.SpawnAttachedTo(null, home.GridCoords);
                var data = em.AddComponent<SalvageMagnetDataComponent>(owner);
                var machine = em.SpawnAttachedTo(null, home.GridCoords);
                var magnet = em.AddComponent<SalvageMagnetComponent>(machine);
                data.Offered.Clear();
                // Both seeds select the enabled asynchronous ChunkDebris generator.
                // The four historical asteroid configurations are disabled on Frontier.
                var seed = cycle == 0 ? 21 : 40;
                Assert.That(salvage.GetSalvageOffering(seed) is DebrisOffering { Id: "ChunkDebris" }, Is.True);
                data.Offered.Add(seed);
                var before = em.EntityQuery<MapComponent>(true).Select(c => c.Owner).ToHashSet();
                completed = deletion.GetSourceMetrics()[(int) RetirementSource.AsteroidMagnet].Completed;
                generation = salvage.TakeMagnetOffer((owner, data), 0, (machine, magnet));
                Assert.That(generation.IsCompleted, Is.False);
                var stage = em.EntityQuery<MapComponent>(true).Single(c => !before.Contains(c.Owner));
                staging = stage.Owner;
                em.DeleteEntity(machine);

                // Neither a player nor an owned ship may be swept up when the
                // async generator returns after the magnet has been destroyed.
                body = em.SpawnAttachedTo(null, new EntityCoordinates(staging, new Vector2(300, 300)));
                Assert.That(pair.Server.PlayerMan.SetAttachedEntity(session, body), Is.True);
                var grid = maps.CreateGridEntity(stage.MapId);
                ship = grid.Owner;
                em.System<SharedTransformSystem>().SetLocalPosition(ship, new Vector2(500, 500));
                maps.SetTile(grid, Vector2i.Zero, home.Tile.Tile);
                em.EnsureComponent<ShipOwnershipComponent>(ship).OwnerUserId = session.UserId;
            });

            await Pump(pair, () => generation.IsCompleted);
            await generation;
            await pair.RunTicksSync(3);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(deletion.IsPending(staging), Is.True);
                Assert.That(deletion.IsPending(home.MapUid), Is.False);
                Assert.That(session.AttachedEntity, Is.EqualTo(body));
                em.System<SharedTransformSystem>().SetCoordinates(body, home.GridCoords);
            });
            await pair.RunTicksSync(3);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(deletion.IsPending(staging), Is.True);
                Assert.That(em.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(staging));
                em.System<SharedTransformSystem>().SetCoordinates(ship,
                    new EntityCoordinates(home.MapUid, new Vector2(500 + cycle * 10, 500)));
            });
            // Finalizing a map can end this tick's slice. Its queue entry and
            // completion counter are settled when the lane runs again.
            await Pump(pair, () => !em.EntityExists(staging) && !deletion.IsPending(staging));
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(deletion.GetSourceMetrics()[(int) RetirementSource.AsteroidMagnet].Completed,
                    Is.EqualTo(completed + 1));
                Assert.That(em.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(home.MapUid));
                Assert.That(em.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(home.MapUid));
                pair.Server.PlayerMan.SetAttachedEntity(session, null);
            });
        }
        await pair.CleanReturnAsync();
    }
}
