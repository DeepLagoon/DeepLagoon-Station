using System;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._Mono.Cleanup;
using Content.Shared.Cargo.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CooperativeGridCleanupTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task AppraisalDeletesCheapGridButRechecksCargoAddedBetweenTicks(bool addValuableCargo)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var state = entities.EnsureComponent<GridCleanupGridComponent>(world.Grid);
            state.CleanupAccumulator = TimeSpan.MaxValue;
            state.IgnoreIFF = state.IgnorePowered = true;
            state.DistanceOverride = 0;
            for (var i = 0; i < 1024; i++)
            {
                var item = entities.SpawnEntity(null, new EntityCoordinates(world.Grid, 0.5f, 0.5f));
                entities.EnsureComponent<StaticPriceComponent>(item).Price = 1;
            }
            typeof(GridCleanupSystem).GetMethod("ProcessCleanupCandidate", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(entities.System<GridCleanupSystem>(), new object[] { world.Grid.Owner });
        });
        await pair.RunTicksSync(1);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(world.Grid), Is.True, "A large appraisal must yield before deleting the grid.");
            if (addValuableCargo)
            {
                var item = entities.SpawnEntity(null, new EntityCoordinates(world.Grid, 0.5f, 0.5f));
                entities.EnsureComponent<StaticPriceComponent>(item).Price = 100000;
            }
        });
        await pair.RunTicksSync(180);
        await pair.Server.WaitAssertion(() => Assert.That(entities.EntityExists(world.Grid), Is.EqualTo(addValuableCargo),
            "Cargo added during appraisal must invalidate the old price before cleanup can commit."));
        await pair.CleanReturnAsync();
    }
}
