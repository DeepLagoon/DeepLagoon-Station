using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Content.Shared.Decals;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using ClientDecals = Content.Client.Decals.DecalSystem;
using static Content.Shared.Decals.DecalGridComponent;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class DecalChunkArrivalTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    [Test]
    public async Task ChunksWaitForComponentAndUnknownRemovalCancelsPendingData()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var world = await pair.CreateTestMap();
        NetEntity netGrid = default;
        await pair.Server.WaitPost(() => netGrid = pair.Server.EntMan.GetNetEntity(world.Grid));
        await pair.RunTicksSync(15);
        await pair.Client.WaitAssertion(() =>
        {
            var entities = pair.Client.EntMan;
            var decals = entities.System<ClientDecals>();
            var receive = typeof(ClientDecals).GetMethod("OnChunkUpdate", Flags)!;
            var index = Vector2i.Zero;
            var id = pair.Client.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<DecalPrototype>().First().ID;
            var chunk = new DecalChunk(new Dictionary<uint, Decal>
            {
                [123] = new Decal(new Vector2(0.5f), id, null, Angle.Zero, 0, false),
            });
            var uid = entities.GetEntity(netGrid);
            Assert.That(uid.Valid, Is.True);
            entities.RemoveComponent<DecalGridComponent>(uid);
            receive.Invoke(decals, new object[] { new DecalChunkUpdateEvent
            {
                Data = new() { [netGrid] = new() { [index] = chunk } },
            } });
            Assert.That(PendingCount(decals), Is.EqualTo(1));
            var component = entities.AddComponent<DecalGridComponent>(uid);
            decals.FrameUpdate(0);
            Assert.That(component.DecalIndex[123], Is.EqualTo(index), "An early chunk update must survive component creation.");
            Assert.That(PendingCount(decals), Is.Zero);

            var unknown = new NetEntity(1000000000);
            Assert.That(entities.TryGetEntity(unknown, out _), Is.False);
            receive.Invoke(decals, new object[] { new DecalChunkUpdateEvent
            {
                Data = new() { [unknown] = new() { [index] = chunk } },
            } });
            Assert.That(PendingCount(decals), Is.EqualTo(1));
            receive.Invoke(decals, new object[] { new DecalChunkUpdateEvent
            {
                RemovedChunks = new() { [unknown] = new() { index } },
            } });
            var oversized = new Dictionary<Vector2i, DecalChunk>();
            for (var i = 0; i < 5000; i++)
                oversized.Add(new Vector2i(i, 0), chunk);
            receive.Invoke(decals, new object[] { new DecalChunkUpdateEvent
            {
                Data = new() { [unknown] = oversized },
            } });
            Assert.That(PendingCount(decals), Is.LessThanOrEqualTo(4096));
            Assert.That(typeof(ClientDecals).GetField("_needsResync", Flags)!.GetValue(decals), Is.True,
                "Buffer overflow must request a fresh visible snapshot rather than permanently lose decals.");
            typeof(ClientDecals).GetMethod("ClearPendingChunks", Flags)!.Invoke(decals, null);
            Assert.That(PendingCount(decals), Is.Zero);
            Assert.That(PendingCount(decals), Is.Zero, "A grid leaving PVS before it arrives must not retain old decals.");
            // Repeated removals of culled/deleted grids are harmless and must not emit 0/n0D errors.
            receive.Invoke(decals, new object[] { new DecalChunkUpdateEvent
            {
                RemovedChunks = new() { [unknown] = new() { index } },
            } });
        });
        await pair.CleanReturnAsync();
    }

    private static int PendingCount(ClientDecals system) => (int) typeof(ClientDecals)
        .GetField("_pendingChunkCount", Flags)!.GetValue(system)!;
}
