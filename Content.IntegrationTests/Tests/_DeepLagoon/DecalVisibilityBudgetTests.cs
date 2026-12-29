using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Numerics;
using Content.Server.Decals;
using Content.Shared.Decals;
using Content.Shared.GameTicking;
using Moq;
using Robust.Server.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Threading;
using ClientDecals = Content.Client.Decals.DecalSystem;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class DecalVisibilityBudgetTests
{
    [Test]
    public async Task IdleVisibilityIsBoundedButDirtyDecalsAreSentImmediately()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true, InLobby = true });
        var world = await pair.CreateTestMap();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var calls = 0;
        var ticksPerSecond = 0;
        DecalSystem decals = null;
        object original = null;
        uint decalId = 0;
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            ticksPerSecond = pair.Server.CfgMan.GetCVar(Robust.Shared.CVars.NetTickrate);
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, true);
            if (pair.Player!.Status != Robust.Shared.Enums.SessionStatus.InGame)
                pair.Server.PlayerMan.JoinGame(pair.Player);
            decals = entities.System<DecalSystem>();
            var field = typeof(DecalSystem).GetField("_parMan", flags)!;
            original = field.GetValue(decals);
            var parallel = new Mock<IParallelManager>();
            parallel.Setup(p => p.ProcessNow(It.IsAny<IParallelRobustJob>(), It.IsAny<int>()))
                .Callback<IParallelRobustJob, int>((job, count) =>
                {
                    calls += count;
                    for (var i = 0; i < count; i++) job.Execute(i);
                });
            field.SetValue(decals, parallel.Object);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Player!,
                entities.SpawnEntity("MobObserver", new EntityCoordinates(world.Grid, new System.Numerics.Vector2(0.5f))));
            decals.Update(0);
            Assert.That(calls, Is.GreaterThan(0), "The fixture must have an in-game session with PVS enabled.");
            calls = 0;
        });
        try
        {
            await pair.RunTicksSync(ticksPerSecond);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(calls, Is.InRange(4, 6), "Idle visibility must run about five times per second, not every tick.");
                var entities = pair.Server.EntMan;
                var id = pair.Server.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<DecalPrototype>().First().ID;
                Assert.That(decals.TryAddDecal(id, new EntityCoordinates(world.Grid, new System.Numerics.Vector2(0.5f)), out decalId), Is.True);
                var before = calls;
                decals.Update(0);
                Assert.That(calls, Is.EqualTo(before + 1), "New decals must bypass the visibility interval.");
                Assert.That(decals.RemoveDecal(world.Grid, decalId), Is.True);
                decals.Update(0);
                Assert.That(calls, Is.EqualTo(before + 2), "Removed decals must bypass the visibility interval.");
                var sent = (Dictionary<ICommonSession, Dictionary<NetEntity, HashSet<Robust.Shared.Maths.Vector2i>>>)
                    typeof(DecalSystem).GetField("_previousSentChunks", flags)!.GetValue(decals)!;
                Assert.That(sent[pair.Player!].Count, Is.GreaterThan(0), "Returning query dictionaries to the pool must retain session-owned sets.");

                var maps = entities.System<SharedMapSystem>();
                var far = maps.CreateGridEntity(world.MapId);
                var transform = entities.System<SharedTransformSystem>();
                transform.SetCoordinates(far, new EntityCoordinates(world.MapUid, new Vector2(250, 0)));
                transform.SetLocalRotation(far, Angle.FromDegrees(37));
                var tile = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
                maps.SetTile(far, Vector2i.Zero, tile);
                var coords = new EntityCoordinates(far, new Vector2(0.5f));
                Assert.That(decals.TryAddDecal(id, coords, out var remoteId), Is.True);
                decals.Update(0);
                Assert.That(calls, Is.EqualTo(before + 2), "Distant changes must not invalidate an idle viewer.");

                var camera = entities.SpawnAttachedTo(null, coords);
                var views = entities.System<ViewSubscriberSystem>();
                views.AddViewSubscriber(camera, pair.Player!);
                Assert.That(decals.SetDecalZIndex(far, remoteId, 3), Is.True);
                decals.Update(0);
                Assert.That(calls, Is.EqualTo(before + 3), "New cameras must receive edits before the next visibility sweep.");
                views.RemoveViewSubscriber(camera, pair.Player!);
                Assert.That(decals.RemoveDecal(far, remoteId), Is.True);
                decals.Update(0);
                Assert.That(calls, Is.EqualTo(before + 4), "Previous observers must receive removals after detaching.");

                var remote = entities.GetNetEntity(far.Owner);
                var cfg = pair.Server.CfgMan;
                var range = cfg.GetCVar(Robust.Shared.CVars.NetMaxUpdateRange);
                Assert.That(sent[pair.Player!].ContainsKey(remote), Is.False);
                cfg.SetCVar(Robust.Shared.CVars.NetMaxUpdateRange, 600f);
                decals.Update(0);
                Assert.That(sent[pair.Player!].ContainsKey(remote), Is.True);
                cfg.SetCVar(Robust.Shared.CVars.NetMaxUpdateRange, range);
                decals.Update(0);
                Assert.That(sent[pair.Player!].ContainsKey(remote), Is.False);

                typeof(DecalSystem).GetMethod("OnRoundCleanup", flags)!
                    .Invoke(decals, new object[] { new RoundRestartCleanupEvent() });
                Assert.That(sent, Is.Empty);
                decals.Update(0);
                Assert.That(sent[pair.Player!].ContainsKey(entities.GetNetEntity(world.Grid)), Is.True,
                    "An in-game session surviving cleanup needs a fresh visibility snapshot.");
            });
            await pair.RunTicksSync(10);
        }
        finally
        {
            await pair.Server.WaitPost(() => typeof(DecalSystem).GetField("_parMan", flags)!.SetValue(decals, original));
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ClientDropsLastDecalAndStaleDataAfterResyncAndPvsToggle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var world = await pair.CreateTestMap();
        var grid = world.Grid.Owner;
        NetEntity netGrid = default;
        uint id = 0;
        const string prototype = "FullTileOverlayGreyscale";
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, true);
            var entities = pair.Server.EntMan;
            netGrid = entities.GetNetEntity(grid);
            var observer = entities.SpawnEntity("MobObserver", world.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), observer);
            Assert.That(entities.System<DecalSystem>().TryAddDecal(prototype, world.GridCoords, out id), Is.True);
        });

        async Task Check(int expected)
        {
            await pair.RunTicksSync(20);
            await pair.Client.WaitAssertion(() =>
            {
                var entities = pair.Client.EntMan;
                var gridComponent = entities.GetComponent<DecalGridComponent>(entities.GetEntity(netGrid));
                var chunks = gridComponent.ChunkCollection.ChunkCollection;
                Assert.That(chunks.Values.Sum(chunk => chunk.Decals.Count), Is.EqualTo(expected));
            });
        }

        await Check(1);
        await pair.Server.WaitAssertion(() =>
            Assert.That(pair.Server.EntMan.System<DecalSystem>().RemoveDecal(grid, id), Is.True));
        await Check(0);

        // Simulate a delayed packet that left data behind after the server
        // stopped tracking the old decal. A snapshot must also clear empties.
        await pair.Client.WaitAssertion(() =>
        {
            var decals = pair.Client.EntMan.System<ClientDecals>();
            var chunk = new DecalGridComponent.DecalChunk(new Dictionary<uint, Decal>
            {
                [id] = new Decal(Vector2.Zero, prototype, null, Angle.Zero, 0, false),
            });
            typeof(ClientDecals).GetMethod("OnChunkUpdate", flags)!.Invoke(decals, new object[]
            {
                new DecalChunkUpdateEvent { Data = new() { [netGrid] = new() { [Vector2i.Zero] = chunk } } },
            });
        });
        await Check(1);
        await pair.Server.WaitAssertion(() =>
        {
            var decals = pair.Server.EntMan.System<DecalSystem>();
            typeof(DecalSystem).GetMethod("OnChunkResyncRequest", flags)!.Invoke(decals, new object[]
            {
                new RequestDecalChunkResyncEvent(), new EntitySessionEventArgs(pair.Server.PlayerMan.Sessions.Single()),
            });
        });
        await Check(0);
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, false);
            var decals = pair.Server.EntMan.System<DecalSystem>();
            Assert.That(decals.TryAddDecal(prototype, world.GridCoords, out id), Is.True);
        });
        await Check(1);
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, true);
            Assert.That(pair.Server.EntMan.System<DecalSystem>().RemoveDecal(grid, id), Is.True);
        });
        await Check(0);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EmptyFlightSendsFirstDecalAndReentryClearsLastAlongsideDenseGrid()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var ship = await pair.CreateTestMap();
        var station = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var decals = e.System<DecalSystem>();
        var trans = e.System<SharedTransformSystem>();
        var player = pair.Player!;
        var shipCoords = new EntityCoordinates(ship.Grid, new Vector2(.5f));
        EntityUid observer = default;
        NetEntity vessel = default, dock = default;
        uint id = 0;
        const string prototype = "FullTileOverlayGreyscale";
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Dictionary<NetEntity, HashSet<Vector2i>> Visible() =>
            ((Dictionary<ICommonSession, Dictionary<NetEntity, HashSet<Vector2i>>>)
                typeof(DecalSystem).GetField("_previousSentChunks", flags)!.GetValue(decals)!)[player];
        HashSet<EntityUid> Markers() => (HashSet<EntityUid>)
            typeof(DecalSystem).GetField("_gridsWithRemovals", flags)!.GetValue(decals)!;

        async Task Check(NetEntity net, params int[] columns)
        {
            await pair.RunTicksSync(20);
            await pair.Client.WaitAssertion(() =>
            {
                var client = pair.Client.EntMan;
                var component = client.GetComponent<DecalGridComponent>(client.GetEntity(net));
                Assert.That(component.ChunkCollection.ChunkCollection.Keys,
                    Is.EquivalentTo(columns.Select(x => new Vector2i(x, 0))));
                Assert.That(component.ChunkCollection.ChunkCollection.Values.Sum(c => c.Decals.Count), Is.EqualTo(columns.Length));
            });
        }

        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, true);
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetMaxUpdateRange, 25f);
            if (player.Status != Robust.Shared.Enums.SessionStatus.InGame)
                pair.Server.PlayerMan.JoinGame(player);
            vessel = e.GetNetEntity(ship.Grid);
            dock = e.GetNetEntity(station.Grid);
            observer = e.SpawnAttachedTo("MobObserver", shipCoords);
            pair.Server.PlayerMan.SetAttachedEntity(player, observer);
            decals.UpdatePlayer(player); // initial snapshot before flight, regardless of the visibility bucket
            trans.SetCoordinates(ship.Grid, new EntityCoordinates(station.MapUid, 650, 0));
            trans.SetLocalRotation(ship.Grid, Angle.FromDegrees(31));
            decals.UpdatePlayer(player);
            Assert.That(Visible()[vessel], Is.Empty, "Empty grids need no ordinary chunk indices.");
            Assert.That(decals.TryAddDecal(prototype, shipCoords, out id), Is.True);
            decals.Update(0);
            Assert.That(Visible()[vessel], Is.EquivalentTo(new[] { Vector2i.Zero }));
        });
        await Check(vessel, 0);
        await pair.Server.WaitAssertion(() =>
        {
            trans.SetCoordinates(observer, station.GridCoords);
            decals.UpdatePlayer(player);
            Assert.That(Visible().ContainsKey(vessel), Is.False);
            Assert.That(Visible().ContainsKey(dock), Is.True);
            Assert.That(decals.RemoveDecal(ship.Grid, id), Is.True);
            decals.Update(0);
            Assert.That(Markers().Contains(ship.Grid), Is.True);
        });
        await pair.RunTicksSync(12);

        // A delayed update may be in the client's pending queue while the grid
        // is absent. Re-entry must clear it without asking for a full resync.
        await pair.Client.WaitAssertion(() =>
        {
            var chunk = new DecalGridComponent.DecalChunk(new Dictionary<uint, Decal>
            {
                [id] = new Decal(Vector2.Zero, prototype, null, Angle.Zero, 0, false),
            });
            typeof(ClientDecals).GetMethod("OnChunkUpdate", flags)!.Invoke(
                pair.Client.EntMan.System<ClientDecals>(), new object[]
                {
                    new DecalChunkUpdateEvent { Data = new() { [vessel] = new() { [Vector2i.Zero] = chunk } } },
                });
        });
        await pair.Server.WaitAssertion(() =>
        {
            trans.SetCoordinates(observer, shipCoords);
            decals.UpdatePlayer(player);
            Assert.That(Visible()[vessel].Contains(Vector2i.Zero), Is.True);
        });
        await Check(vessel);

        await pair.Server.WaitAssertion(() =>
        {
            trans.SetCoordinates(observer, new EntityCoordinates(station.Grid, .5f, .5f));
            e.DeleteEntity(ship.Grid);
            Assert.That(Markers().Contains(ship.Grid), Is.False);
            var tile = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = 1; x <= 8 * DecalSystem.ChunkSize; x++)
                tiles.Add((new Vector2i(x, 0), tile));
            e.System<SharedMapSystem>().SetTiles(station.Grid, tiles);
            for (var x = 0; x <= 8; x++)
            {
                var point = new EntityCoordinates(station.Grid, x * DecalSystem.ChunkSize + .5f, .5f);
                Assert.That(decals.TryAddDecal(prototype, point, out _), Is.True);
            }
            decals.Update(0);
            Assert.That(Visible()[dock].Contains(new Vector2i(-1, 0)), Is.True,
                "Nine populated chunks should use the complete rectangle.");
        });
        await Check(dock, 0, 1);
        await pair.Server.WaitAssertion(() =>
        {
            trans.SetCoordinates(observer, new EntityCoordinates(station.Grid, 128.5f, .5f));
            decals.UpdatePlayer(player);
        });
        await Check(dock, 2, 3, 4, 5);

        // Administrative tools can replace the entire component on a live
        // grid. The old visible indices still require explicit removals.
        await pair.Server.WaitAssertion(() =>
        {
            e.RemoveComponent<DecalGridComponent>(station.Grid);
            e.EnsureComponent<DecalGridComponent>(station.Grid);
            decals.Update(0);
            Assert.That(Markers().Contains(station.Grid), Is.True);
        });
        await Check(dock);
        await pair.Server.WaitAssertion(() =>
        {
            var point = new EntityCoordinates(station.Grid, 128.5f, .5f);
            Assert.That(decals.TryAddDecal(prototype, point, out _), Is.True);
            decals.Update(0);
        });
        await Check(dock, 4);
        await pair.CleanReturnAsync();
    }
}
