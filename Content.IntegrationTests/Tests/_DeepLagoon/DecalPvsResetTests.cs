using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Decals;
using Content.Shared.Decals;
using Robust.Client.GameStates;
using Robust.Server.GameStates;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class DecalPvsResetTests
{
    [Test]
    public async Task NearbyGridRegainsUnchangedDecalsAfterPagedFullReset()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Connected = true,
            Destructive = true,
        });
        var world = await pair.CreateTestMap();
        var server = pair.Server;
        var client = pair.Client;
        const string prototype = "FullTileOverlayGreyscale";
        var expected = new Dictionary<NetEntity, uint>();
        var loaded = new Dictionary<NetEntity, EntityUid>();
        var deferred = new HashSet<NetEntity>();

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, true);
            server.CfgMan.SetCVar(Robust.Shared.CVars.NetMaxUpdateRange, 25f);
            var e = server.EntMan;
            var maps = e.System<SharedMapSystem>();
            var decals = e.System<DecalSystem>();
            var second = maps.CreateGridEntity(world.MapId);
            e.System<SharedTransformSystem>().SetCoordinates(second.Owner, new EntityCoordinates(world.MapUid, 8, 0));
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            maps.SetTile(second, Vector2i.Zero, tile);

            var session = server.PlayerMan.Sessions.Single();
            if (session.Status != SessionStatus.InGame)
                server.PlayerMan.JoinGame(session);
            var observer = e.SpawnAttachedTo("MobObserver", new EntityCoordinates(world.Grid.Owner, new Vector2(.5f)));
            server.PlayerMan.SetAttachedEntity(session, observer);
            foreach (var grid in new[] { world.Grid.Owner, second.Owner })
            {
                var coords = new EntityCoordinates(grid, new Vector2(.5f));
                Assert.That(decals.TryAddDecal(prototype, coords, out var decal), Is.True);
                expected.Add(e.GetNetEntity(grid), decal);
            }
        });

        void CheckDecal(EntityUid grid, uint id)
        {
            var component = client.EntMan.GetComponent<DecalGridComponent>(grid);
            var chunks = component.ChunkCollection.ChunkCollection;
            Assert.That(chunks.ContainsKey(Vector2i.Zero), Is.True, $"Missing decal chunk on {grid}");
            Assert.That(chunks[Vector2i.Zero].Decals.ContainsKey(id), Is.True);
            Assert.That(chunks[Vector2i.Zero].Decals[id].Id, Is.EqualTo(prototype));
        }

        await pair.RunTicksSync(36);
        await client.WaitAssertion(() =>
        {
            foreach (var (net, id) in expected)
            {
                var grid = client.EntMan.GetEntity(net);
                CheckDecal(grid, id);
                loaded.Add(net, grid);
            }
        });

        // Each grid fits individually, but both must not fit the first page.
        // Confirm that full-state application actually removed a visible grid.
        await server.WaitPost(() => server.CfgMan.SetCVar(PvsUpdateCVars.GridBytes, 4096));
        var states = client.ResolveDependency<IClientGameStateManager>();
        void OnApplied(GameStateAppliedArgs ev)
        {
            if (ev.AppliedState.FromSequence != GameTick.Zero)
                return;
            foreach (var (net, uid) in loaded)
                if (!client.EntMan.EntityExists(uid))
                    deferred.Add(net);
        }

        try
        {
            await client.WaitPost(() =>
            {
                states.GameStateApplied += OnApplied;
                states.RequestFullState();
            });
            await pair.RunTicksSync(96);
            await client.WaitAssertion(() =>
            {
                Assert.That(deferred, Is.Not.Empty, "No grid was omitted from the first full page.");
                foreach (var (net, id) in expected)
                {
                    Assert.That(client.EntMan.TryGetEntity(net, out var grid), Is.True);
                    if (deferred.Contains(net))
                        Assert.That(grid!.Value, Is.Not.EqualTo(loaded[net]));
                    CheckDecal(grid!.Value, id);
                }
            });
        }
        finally
        {
            await client.WaitPost(() => states.GameStateApplied -= OnApplied);
        }

        await pair.CleanReturnAsync();
    }
}
