using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.PersonalStorage;
using Content.Server.Database;
using Content.Server.Preferences.Managers;
using Content.Server.Storage.Components;
using Content.Shared.Interaction;
using Robust.Shared.Asynchronous;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PersonalStorageTransporterRangeTests
{
    [Test]
    public async Task TransporterFollowsMovingGridsAndReturnsSourceIfTerminalLeavesBeforeCommit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var session = await server.AddDummySession("storage_range");
        var preferences = server.ResolveDependency<IServerPreferencesManager>();
        await PoolManager.WaitUntil(server, () => preferences.TryGetCachedPreferences(session.UserId, out _));
        var db = server.ResolveDependency<IServerDbManager>();
        var tasks = server.ResolveDependency<ITaskManager>();
        var recovery = entities.System<CrashRecoverySystem>();
        var storage = entities.System<PersonalStorageSystem>();
        var transforms = entities.System<SharedTransformSystem>();
        var maps = entities.System<SharedMapSystem>();
        var pending = (IDictionary) typeof(PersonalStorageSystem)
            .GetField("_work", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(storage)!;
        var scope = "range" + Guid.NewGuid().ToString("N");
        EntityUid actor = default, transporter = default, box = default, item = default;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(RecoveryCVars.Scope, scope);
            server.CfgMan.SetCVar(RecoveryCVars.Enabled, true);
        });
        await PoolManager.WaitUntil(server, () => recovery.Ready, 3600);
        await server.WaitAssertion(() =>
        {
            var read = db.ReadEconomyAccountAsync(session.UserId.UserId, preferences.GetPreferences(session.UserId).SelectedCharacterIndex);
            tasks.BlockWaitOnTask(read);
            var account = read.GetAwaiter().GetResult();
            actor = entities.SpawnEntity("MobHumanDummy", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(session, actor);
            recovery.RegisterBody(actor, session.UserId.UserId, account.Profile, account.Slot);
            transporter = entities.SpawnEntity("DLPersonalStorageTransporter", map.GridCoords);
            item = entities.SpawnEntity("Crowbar", map.GridCoords);

            void Use(bool accepted)
            {
                var ev = new AfterInteractEvent(actor, transporter, item, map.GridCoords, true);
                entities.EventBus.RaiseLocalEvent(transporter, ev);
                Assert.That(ev.Handled, Is.True);
                Assert.That(pending.Count, Is.EqualTo(accepted ? 1 : 0));
                Assert.That(entities.EntityExists(item), Is.True);
            }

            Use(false); // No box on the map.
            box = entities.SpawnEntity("DLPersonalStorageBox", map.GridCoords.Offset(new Vector2(10.01f, 0)));
            Use(false);

            // Same map, different grid: local coordinates alone must not grant access.
            var otherGrid = maps.CreateGridEntity(entities.GetComponent<TransformComponent>(actor).MapID);
            transforms.SetCoordinates(otherGrid, entities.GetComponent<TransformComponent>(map.Grid).Coordinates.Offset(new Vector2(100, 0)));
            transforms.SetCoordinates(box, new EntityCoordinates(otherGrid, 0, 0));
            Use(false);

            // Equal world positions on different maps must not grant access either.
            var otherMap = maps.CreateMap(out _);
            transforms.SetCoordinates(box, new EntityCoordinates(otherMap, 0, 0));
            Use(false);

            // An unopened kit or a box hidden inside cargo is not an access point.
            var crate = entities.SpawnEntity("CrateGenericSteel", map.GridCoords);
            Assert.That(entities.System<SharedContainerSystem>().Insert(box,
                entities.GetComponent<EntityStorageComponent>(crate).Contents), Is.True);
            Use(false);
            entities.System<SharedContainerSystem>().TryRemoveFromContainer(box, force: true);

            transforms.SetCoordinates(box, map.GridCoords.Offset(new Vector2(10, 0)));
            // Translate and rotate the grid before interacting; the 10 m boundary is inclusive.
            transforms.SetCoordinates(map.Grid, entities.GetComponent<TransformComponent>(map.Grid).Coordinates.Offset(new Vector2(400, 200)));
            transforms.SetLocalRotation(map.Grid, Angle.FromDegrees(90));
            Use(true);

            // Stop after taking the source into staging, then move the box before SQL commit.
            var work = pending.Values.Cast<object>().Single();
            var type = work.GetType();
            var steps = (IEnumerator<bool>) type.GetField("Steps")!.GetValue(work)!;
            var staged = type.GetField("SourceHeld")!;
            var count = 0;
            while (!(bool) staged.GetValue(work)!)
            {
                Assert.That(++count, Is.LessThan(10000));
                Assert.That(steps.MoveNext(), Is.True);
            }
            transforms.SetCoordinates(box, map.GridCoords.Offset(new Vector2(11, 0)));
        });
        await PoolManager.WaitUntil(server, () => pending.Count == 0, 1800);
        Assert.That((await db.GetPersonalStorageAsync(scope, recovery.RunIdentity, session.UserId.UserId)).Catalog, Is.Empty);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(item), Is.True);
            Assert.That(entities.GetComponent<TransformComponent>(item).Coordinates, Is.EqualTo(map.GridCoords));
            // A nearby box on another grid also works, using distance on the shared map.
            var adjacentGrid = maps.CreateGridEntity(entities.GetComponent<TransformComponent>(actor).MapID);
            transforms.SetWorldPosition(adjacentGrid, transforms.GetMapCoordinates(actor).Position + new Vector2(9, 0));
            transforms.SetCoordinates(box, new EntityCoordinates(adjacentGrid, 0, 0));
            entities.EventBus.RaiseLocalEvent(transporter, new AfterInteractEvent(actor, transporter, item, map.GridCoords, true));
            Assert.That(pending.Count, Is.EqualTo(1));
            // Movement during the transfer must not cancel access when all three move together.
            transforms.SetCoordinates(map.Grid, entities.GetComponent<TransformComponent>(map.Grid).Coordinates.Offset(new Vector2(-200, 300)));
            transforms.SetLocalRotation(map.Grid, Angle.FromDegrees(180));
            transforms.SetWorldPosition(adjacentGrid, transforms.GetMapCoordinates(actor).Position + new Vector2(9, 0));
        });
        await PoolManager.WaitUntil(server, () => pending.Count == 0, 1800);
        await server.WaitAssertion(() => Assert.That(entities.EntityExists(item), Is.False));
        Assert.That((await db.GetPersonalStorageAsync(scope, recovery.RunIdentity, session.UserId.UserId)).Catalog, Has.Length.EqualTo(1));
        await recovery.CloseNormally();
        await recovery.StopWorker();
        await pair.CleanReturnAsync();
    }
}
