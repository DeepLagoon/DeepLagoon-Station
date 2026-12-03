using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Content.Server.Decals;
using Content.Shared.Decals;
using Moq;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Threading;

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
            });
            await pair.RunTicksSync(10);
        }
        finally
        {
            await pair.Server.WaitPost(() => typeof(DecalSystem).GetField("_parMan", flags)!.SetValue(decals, original));
        }
        await pair.CleanReturnAsync();
    }
}
