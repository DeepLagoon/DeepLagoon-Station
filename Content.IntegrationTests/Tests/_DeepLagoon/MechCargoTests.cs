using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Client.Mech.Ui.Equipment;
using Content.Server.Mech.Components;
using Content.Server.Mech.Systems;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Storage;
using Content.Shared.Tag;
using Robust.Client.UserInterface;
using ItemList = Robust.Client.UserInterface.Controls.ItemList;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class MechCargoTests
{
    [Test]
    public async Task GrabberSkipsUnknownItemsAndBindsTheDisplayedRows()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var map = await pair.CreateTestMap();
        NetEntity first = default, last = default;
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), pilot);
            first = em.GetNetEntity(em.SpawnEntity("SteelOre1", map.GridCoords));
            last = em.GetNetEntity(em.SpawnEntity("GoldOre1", map.GridCoords));
        });
        await pair.RunTicksSync(15);
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client.EntMan;
            using var fragment = new MechGrabberUiFragment();
            var rows = fragment.FindControl<ItemList>("ItemList");
            var ejected = new List<EntityUid>();
            fragment.OnEjectAction += ejected.Add;
            fragment.UpdateContents(new MechGrabberUiState { Contents = [last] });
            fragment.UpdateContents(new MechGrabberUiState { Contents = [first, new NetEntity(1000000000), last] });
            Assert.That(rows.Count, Is.EqualTo(2));
            rows[0].Selected = true;
            rows[1].Selected = true;
            Assert.That(ejected, Is.EqualTo(new[] { client.GetEntity(first), client.GetEntity(last) }));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CargoIsExclusiveToS4AndDoesNotReplaceMechInterfaces()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            foreach (var model in new[] { "AFFlail", "AFFlailE", "AFMace" })
            foreach (var suffix in new[] { "", "TSF", "PDV" })
            {
                var mech = entities.SpawnEntity(model + suffix, map.GridCoords);
                var cargo = entities.GetComponent<MechCargoComponent>(mech);
                Assert.That(cargo.Range, Is.EqualTo(3.75f));
                Assert.That(cargo.Capacity, Is.EqualTo(10));
                var ui = entities.System<SharedUserInterfaceSystem>();
                Assert.That(ui.HasUi(mech, MechUiKey.Key), Is.True);
                Assert.That(ui.HasUi(mech, RadarConsoleUiKey.Key), Is.True);
                Assert.That(ui.HasUi(mech, StorageComponent.StorageUiKey.Key), Is.True);
            }

            foreach (var model in new[] { "AFInterceptor", "AFInterceptorM", "MechRipley" })
            {
                var mech = entities.SpawnEntity(model, map.GridCoords);
                Assert.That(entities.HasComponent<MechCargoComponent>(mech), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MagnetCollectsOnlyLooseDroneRecordersAndStopsAtTen()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var system = entities.System<MechSystem>();
        var containers = entities.System<SharedContainerSystem>();
        var origin = new EntityCoordinates(map.MapUid, 40, 40);
        var near = origin.Offset(new Vector2(3.5f, 0));
        var loose = new List<EntityUid>();
        EntityUid mech = default, pilot = default, crate = default, nested = default, distant = default;
        EntityUid unrelated = default, ore = default;
        await server.WaitAssertion(() =>
        {
            mech = entities.SpawnEntity("AFFlailE", origin);
            pilot = entities.SpawnEntity("MobHuman", origin);
            Assert.That(system.TryInsert(mech, pilot), Is.True);
            Assert.That(entities.GetComponent<MechCargoComponent>(mech).ToggleAction, Is.Not.Null);
            Assert.That(entities.GetComponent<MechCargoComponent>(mech).OpenAction, Is.Not.Null);
            var kinds = new[] { "ClothingBackpackDroneLootT1", "ClothingBackpackDroneLootT21", "ClothingBackpackDroneLootT22" };
            for (var i = 0; i < 11; i++)
            {
                var box = entities.SpawnEntity(kinds[i % kinds.Length], near);
                Assert.That(entities.System<TagSystem>().HasTag(box, "DroneBlackBox"), Is.True);
                loose.Add(box);
            }

            distant = entities.SpawnEntity(kinds[0], origin.Offset(new Vector2(3.85f, 0)));
            crate = entities.SpawnEntity("CrateGenericSteel", near);
            unrelated = entities.SpawnEntity("ClothingBackpackRogueSiliconT0", near);
            ore = entities.SpawnEntity("SteelOre1", near);
            nested = entities.SpawnEntity(kinds[1], near);
            var contents = containers.EnsureContainer<Container>(crate, "test-crate-storage");
            Assert.That(containers.Insert(nested, contents), Is.True);
        });
        await server.WaitRunTicks(60);
        await server.WaitAssertion(() =>
        {
            var storage = entities.GetComponent<StorageComponent>(mech);
            Assert.That(storage.Container.ContainedEntities, Is.Empty);
            entities.EventBus.RaiseLocalEvent(mech, new MechToggleCargoMagnetEvent { Performer = pilot });
            system.InsertBattery(mech, entities.SpawnEntity("PowerCellHigh", origin));
        });
        await server.WaitRunTicks(60);
        await server.WaitAssertion(() =>
        {
            var storage = entities.GetComponent<StorageComponent>(mech);
            Assert.That(storage.Container.ContainedEntities, Is.Empty);
            entities.EventBus.RaiseLocalEvent(mech, new MechToggleCargoMagnetEvent { Performer = pilot });
        });
        await server.WaitRunTicks(60);
        await server.WaitAssertion(() =>
        {
            var storage = entities.GetComponent<StorageComponent>(mech);
            Assert.That(storage.Container.ContainedEntities.Count, Is.EqualTo(10));
            Assert.That(storage.Container.ContainedEntities.All(loose.Contains), Is.True);
            Assert.That(entities.GetComponent<MechComponent>(mech).EquipmentContainer.ContainedEntities, Is.Empty);
            Assert.That(containers.IsEntityOrParentInContainer(nested), Is.True);
            foreach (var other in new[] { distant, unrelated, ore, crate })
                Assert.That(containers.IsEntityOrParentInContainer(other), Is.False);

            var overflow = loose.Single(box => !storage.Container.Contains(box));
            Assert.That(entities.System<Content.Shared.Storage.EntitySystems.SharedStorageSystem>().Insert(mech, overflow, out _), Is.False);

            system.BreakMech(mech);
            system.BreakMech(mech);
            Assert.That(storage.Container.ContainedEntities, Is.Empty);
            foreach (var box in loose)
            {
                Assert.That(entities.EntityExists(box), Is.True);
                Assert.That(containers.IsEntityOrParentInContainer(box), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PilotCanUnloadASelectedRecorderThroughTheStorageUi()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var system = entities.System<MechSystem>();
        EntityUid mech = default, secondMech = default, pilot = default, box = default;
        await pair.Server.WaitAssertion(() =>
        {
            var origin = new EntityCoordinates(map.MapUid, 6, 6);
            mech = entities.SpawnEntity("AFMace", origin);
            pilot = entities.SpawnEntity("MobHuman", origin);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), pilot);
            Assert.That(system.TryInsert(mech, pilot), Is.True);
            system.InsertBattery(mech, entities.SpawnEntity("PowerCellHigh", origin));

            var secondOrigin = origin.Offset(new Vector2(3.5f, 0));
            secondMech = entities.SpawnEntity("AFFlail", secondOrigin);
            Assert.That(system.TryInsert(secondMech, entities.SpawnEntity("MobHuman", secondOrigin)), Is.True);
            system.InsertBattery(secondMech, entities.SpawnEntity("PowerCellHigh", secondOrigin));
            box = entities.SpawnEntity("ClothingBackpackDroneLootT22", origin.Offset(new Vector2(1f, 0)));
        });
        await pair.RunTicksSync(60);
        await pair.Server.WaitAssertion(() =>
        {
            var first = entities.GetComponent<StorageComponent>(mech).Container;
            var second = entities.GetComponent<StorageComponent>(secondMech).Container;
            Assert.That(first.Contains(box) || second.Contains(box), Is.True);
            Assert.That(first.ContainedEntities.Count + second.ContainedEntities.Count, Is.EqualTo(1));

            // Make the destination deterministic regardless of query order.
            if (second.Contains(box))
            {
                var storage = entities.System<Content.Shared.Storage.EntitySystems.SharedStorageSystem>();
                Assert.That(storage.Insert(mech, box, out _), Is.True);
            }
            system.RemoveBattery(secondMech);
            entities.EventBus.RaiseLocalEvent(mech, new MechOpenCargoEvent { Performer = pilot });
            Assert.That(entities.System<SharedUserInterfaceSystem>().IsUiOpen(mech, StorageComponent.StorageUiKey.Key, pilot), Is.True);
        });
        var netMech = entities.GetNetEntity(mech);
        var netBox = entities.GetNetEntity(box);
        await pair.RunTicksSync(20);
        await pair.Client.WaitAssertion(() => pair.Client.EntMan.RaisePredictiveEvent(new StorageInteractWithItemEvent(netBox, netMech)));
        await pair.RunTicksSync(60);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<MechComponent>(mech).PilotSlot.ContainedEntity, Is.EqualTo(pilot));
            Assert.That(entities.GetComponent<MechCargoComponent>(mech).MagnetEnabled, Is.False);
            Assert.That(entities.EntityExists(box), Is.True);
            Assert.That(entities.System<SharedContainerSystem>().IsEntityOrParentInContainer(box), Is.False);
            Assert.That(entities.GetComponent<StorageComponent>(mech).Container.ContainedEntities, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }
}
