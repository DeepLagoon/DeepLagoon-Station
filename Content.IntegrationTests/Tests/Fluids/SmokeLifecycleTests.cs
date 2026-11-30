using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Fluids.EntitySystems;
using Content.Shared.Chemistry.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests.Fluids;

[TestFixture, NonParallelizable]
public sealed class SmokeLifecycleTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task MissingCloudStopsAffectingEntities(bool deleteCloud)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var cloud = em.SpawnEntity(null, map.GridCoords);
            em.AddComponent<SmokeComponent>(cloud);
            var target = em.SpawnEntity(null, map.GridCoords);
            var affected = em.AddComponent<SmokeAffectedComponent>(target);
            affected.SmokeEntity = cloud;
            affected.NextSecond = TimeSpan.Zero;
            if (deleteCloud)
                em.DeleteEntity(cloud);
            else
                em.RemoveComponent<SmokeComponent>(cloud);

            em.System<SmokeSystem>().Update(0);
            Assert.That(em.HasComponent<SmokeAffectedComponent>(target), Is.False,
                "An expired source must not leave an effect that retries every second.");
            em.DeleteEntity(map.MapUid);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ContactEndingWithoutPhysicsClearsTheEffect()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var cloud = em.SpawnEntity(null, map.GridCoords);
            em.AddComponent<SmokeComponent>(cloud);
            var target = em.SpawnEntity(null, map.GridCoords);
            em.AddComponent<SmokeAffectedComponent>(target).SmokeEntity = cloud;
            var ended = new EndCollideEvent(cloud, target, "smoke", "target", null, null, null, null);
            em.EventBus.RaiseLocalEvent(cloud, ref ended);
            Assert.That(em.HasComponent<SmokeAffectedComponent>(target), Is.False,
                "The last contact can end after the target's physics component has gone.");
            em.DeleteEntity(map.MapUid);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StaleSourceCanSwitchToALiveContact(bool recoverOnUpdate)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid target = default;
        EntityUid cloud = default;
        EntityUid stale = default;
        await pair.Server.WaitAssertion(() =>
        {
            stale = em.SpawnEntity(null, map.GridCoords);
            em.AddComponent<SmokeComponent>(stale);
            target = em.SpawnEntity("MobHuman", map.GridCoords);
            cloud = em.SpawnEntity("Smoke", map.GridCoords);
            em.System<SmokeSystem>().StartSmoke(cloud, new Solution("Water", 10), 60, 0);
            var affected = em.EnsureComponent<SmokeAffectedComponent>(target);
            affected.SmokeEntity = stale;
            affected.NextSecond = TimeSpan.MaxValue;
            if (!recoverOnUpdate)
                em.RemoveComponent<SmokeComponent>(stale);
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            var body = em.GetComponent<PhysicsComponent>(target);
            Assert.That(em.System<SharedPhysicsSystem>().GetContactingEntities(target, body), Does.Contain(cloud),
                "The replacement source must be an actual physical contact.");
            if (recoverOnUpdate)
            {
                em.RemoveComponent<SmokeComponent>(stale);
                em.GetComponent<SmokeAffectedComponent>(target).NextSecond = TimeSpan.Zero;
                em.System<SmokeSystem>().Update(0);
            }
            Assert.That(em.GetComponent<SmokeAffectedComponent>(target).SmokeEntity, Is.EqualTo(cloud));
            em.DeleteEntity(map.MapUid);
        });
        await pair.CleanReturnAsync();
    }
}
