using System.Collections;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ZLevelMovementQueueTests
{
    [Test]
    public async Task SettledBodiesCanAllSleepInOneReverseUpdateWithoutSkippingNeighbours()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var z = e.System<CEZLevelsSystem>();
            e.AddComponent<CEZMapComponent>(e.GetComponent<TransformComponent>(map.Grid).MapUid!.Value);
            var items = new EntityUid[64];
            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i] = e.SpawnEntity("Screwdriver", map.GridCoords);
                var body = e.EnsureComponent<CEZPhysicsComponent>(item);
                body.TimeToSleep = 0;
                body.SleepThreshold = 1;
                z.WakeBody(item);
            }
            typeof(CESharedZLevelsSystem).GetMethod("UpdateZPhysics", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(z, new object[] { 1f / 30 });
            foreach (var item in items)
            {
                Assert.That(e.GetComponent<CEZPhysicsComponent>(item).Sleeping, Is.True);
                Assert.That(z.ActiveBodies, Does.Not.Contain(item));
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RepeatedMovesUseFinalGroundAndCanBeQueuedAgain(bool verticalMap)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var z = e.System<CEZLevelsSystem>();
            var tf = e.System<SharedTransformSystem>();
            var root = e.GetComponent<TransformComponent>(map.Grid).MapUid!.Value;
            if (verticalMap) e.AddComponent<CEZMapComponent>(root);
            var item = e.SpawnEntity("Screwdriver", map.GridCoords);
            var body = e.EnsureComponent<CEZPhysicsComponent>(item);
            // Stale terrain from a previous position must be replaced on either map kind.
            body.CachedGroundHeight = .75f;
            body.CachedStickyGround = true;
            for (var i = 0; i < 32; i++)
                tf.SetCoordinates(item, new EntityCoordinates(map.Grid, new Vector2(.25f + i * .01f, .5f)));

            var pending = (IList)typeof(CESharedZLevelsSystem).GetField("_dirtyMovementBodies", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(z)!;
            Assert.That(pending.Cast<EntityUid>().Count(uid => uid == item), Is.EqualTo(verticalMap ? 1 : 0));
            void Process() => typeof(CESharedZLevelsSystem).GetMethod("UpdateDirtyMovement", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(z, null);
            Process();
            Assert.That(body.CachedGroundHeight, Is.Zero);
            Assert.That(body.CachedStickyGround, Is.False);
            Assert.That(pending.Cast<EntityUid>(), Does.Not.Contain(item));

            tf.SetCoordinates(item, new EntityCoordinates(map.Grid, new Vector2(.75f, .5f)));
            Assert.That(pending.Cast<EntityUid>().Count(uid => uid == item), Is.EqualTo(verticalMap ? 1 : 0));
            Process();
            Assert.That(body.CachedGroundHeight, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WakeSleepAndDeletionDoNotLeaveDuplicateOrStaleActiveBodies()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var z = e.System<CEZLevelsSystem>();
            e.EnsureComponent<CEZMapComponent>(e.GetComponent<TransformComponent>(map.Grid).MapUid!.Value);
            var item = e.SpawnEntity("Screwdriver", map.GridCoords);
            e.EnsureComponent<CEZPhysicsComponent>(item);
            z.WakeBody(item);
            z.WakeBody(item);
            Assert.That(z.ActiveBodies.Count(uid => uid == item), Is.EqualTo(1));
            z.SleepBody(item);
            z.SleepBody(item);
            Assert.That(z.ActiveBodies, Does.Not.Contain(item));
            z.WakeBody(item);
            e.DeleteEntity(item);
            Assert.That(z.ActiveBodies, Does.Not.Contain(item));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RotationDoesNotQueueTerrainAndGridMapChangesWakeItsChildren()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var z = e.System<CEZLevelsSystem>();
            var tf = e.System<SharedTransformSystem>();
            var item = e.SpawnEntity("Screwdriver", map.GridCoords);
            var body = e.EnsureComponent<CEZPhysicsComponent>(item);
            z.WakeBody(item);
            Assert.That(z.ActiveBodies, Does.Not.Contain(item));
            var destination = e.System<SharedMapSystem>().CreateMap(out _);
            e.AddComponent<CEZMapComponent>(destination);
            tf.SetParent(map.Grid, destination);
            Assert.That(z.ActiveBodies, Does.Contain(item));
            var pending = (IList)typeof(CESharedZLevelsSystem).GetField("_dirtyMovementBodies", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(z)!;
            typeof(CESharedZLevelsSystem).GetMethod("UpdateDirtyMovement", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(z, null);
            tf.SetLocalRotation(item, new Robust.Shared.Maths.Angle(.5));
            Assert.That(pending.Cast<EntityUid>(), Does.Not.Contain(item));
            var ordinary = e.System<SharedMapSystem>().CreateMap(out _);
            body.CachedGroundHeight = .5f;
            body.CachedStickyGround = true;
            tf.SetParent(map.Grid, ordinary);
            Assert.That(z.ActiveBodies, Does.Not.Contain(item));
            Assert.That(body.CachedGroundHeight, Is.Zero);
            Assert.That(body.CachedStickyGround, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
