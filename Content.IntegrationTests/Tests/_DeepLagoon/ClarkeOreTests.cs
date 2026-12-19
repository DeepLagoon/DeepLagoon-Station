using System.Linq;
using Content.Server.Mech.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Station.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ClarkeOreTests
{
    [TestCase("OreBag", false)]
    [TestCase("OreBagOfHolding", true)]
    public async Task MountedBagUsesChassisRangeAndLeavesStationOre(string prototype, bool reachesFarOre)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            for (var x = 1; x <= 3; x++)
                maps.SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);
            var deck = maps.CreateGridEntity(map.MapId);
            em.System<SharedTransformSystem>().SetCoordinates(deck, new EntityCoordinates(map.MapUid, -1, 0));
            maps.SetTile(deck, Vector2i.Zero, map.Tile.Tile);
            em.EnsureComponent<StationMemberComponent>(deck).Station = em.SpawnEntity(null, map.MapCoords);

            var origin = new EntityCoordinates(map.Grid, .5f, .5f);
            var mech = em.SpawnEntity("MechClarkeBattery", origin);
            var pilot = em.SpawnEntity("MobHuman", origin);
            var bag = em.SpawnEntity(prototype, origin);
            Assert.That(em.System<ItemSlotsSystem>().TryGetSlot(mech, ClarkeOreMagnet.SlotId, out var slot), Is.True);
            Assert.That(em.System<SharedContainerSystem>().Insert(bag, slot!.ContainerSlot!), Is.True);
            Assert.That(em.System<MechSystem>().TryInsert(mech, pilot), Is.True);
            var near = em.SpawnEntity("SteelOre1", new EntityCoordinates(map.Grid, 2f, .5f));
            var far = em.SpawnEntity("GoldOre1", new EntityCoordinates(map.Grid, 3f, .5f));
            var foreign = em.SpawnEntity("SilverOre1", new EntityCoordinates(deck, .5f, .5f));
            em.EventBus.RaiseLocalEvent(mech, new MechToggleCargoMagnetEvent { Performer = pilot });
            em.System<MagnetPickupSystem>().Update(0);

            var storage = em.GetComponent<StorageComponent>(bag);
            Assert.That(storage.Container.Contains(near), Is.True);
            Assert.That(storage.Container.Contains(far), Is.EqualTo(reachesFarOre));
            Assert.That(storage.Container.Contains(foreign), Is.False);
            Assert.That(em.GetComponent<TransformComponent>(foreign).ParentUid, Is.EqualTo(deck.Owner));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("OreBag", true)]
    [TestCase("OreBagOfHolding", false)]
    public async Task PilotCanUnloadOreThroughTheMountedBag(string prototype, bool ejectPilot)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        var mechs = em.System<MechSystem>();
        var containers = em.System<SharedContainerSystem>();
        EntityUid clarke = default, pilot = default, bag = default, ore = default;
        NetEntity netBag = default, netOre = default;
        const StorageComponent.StorageUiKey key = StorageComponent.StorageUiKey.Key;

        await pair.Server.WaitAssertion(() =>
        {
            clarke = em.SpawnEntity("MechClarkeBattery", map.GridCoords);
            pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), pilot);
            bag = em.SpawnEntity(prototype, map.GridCoords);
            ore = em.SpawnEntity("SteelOre1", map.GridCoords);
            netBag = em.GetNetEntity(bag);
            netOre = em.GetNetEntity(ore);
            Assert.That(em.System<ItemSlotsSystem>().TryGetSlot(clarke, ClarkeOreMagnet.SlotId, out var slot), Is.True);
            Assert.That(containers.Insert(bag, slot!.ContainerSlot!), Is.True);
            Assert.That(mechs.TryInsert(clarke, pilot), Is.True);
            Assert.That(em.System<Content.Shared.Storage.EntitySystems.SharedStorageSystem>().Insert(bag, ore, out _), Is.True);
        });
        await pair.RunTicksSync(10);
        await pair.Server.WaitAssertion(() =>
        {
            em.EventBus.RaiseLocalEvent(clarke, new MechOpenCargoEvent { Performer = pilot });
            Assert.That(em.System<SharedUserInterfaceSystem>().IsUiOpen(bag, key, pilot), Is.True);
        });
        await pair.RunTicksSync(20);
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client.EntMan;
            var storage = client.GetEntity(netBag);
            Assert.That(client.System<Robust.Client.GameObjects.UserInterfaceSystem>()
                .TryGetOpenUi<Content.Client.Storage.StorageBoundUserInterface>(storage, key, out _), Is.True);
            Assert.That(client.GetComponent<StorageComponent>(storage).StoredItems.ContainsKey(client.GetEntity(netOre)), Is.True);
            client.RaisePredictiveEvent(new StorageInteractWithItemEvent(netOre, netBag));
        });
        await pair.RunTicksSync(20);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.EntityExists(ore), Is.True);
            Assert.That(containers.IsEntityOrParentInContainer(ore), Is.False);
            Assert.That(em.System<SharedUserInterfaceSystem>().IsUiOpen(bag, key, pilot), Is.True);
            if (ejectPilot)
                Assert.That(mechs.TryEject(clarke), Is.True);
            else
                Assert.That(containers.Remove(bag, containers.GetContainer(clarke, ClarkeOreMagnet.SlotId)), Is.True);
            Assert.That(em.System<SharedUserInterfaceSystem>().IsUiOpen(bag, key, pilot), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("OreBag", 2f, 11, 5)]
    [TestCase("OreBagOfHolding", 3f, 19, 9)]
    public async Task ClarkeUsesOnlyTheMountedBag(string prototype, float range, int right, int top)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var mechs = em.System<MechSystem>();
            var slots = em.System<ItemSlotsSystem>();
            var containers = em.System<SharedContainerSystem>();
            var storageSystem = em.System<Content.Shared.Storage.EntitySystems.SharedStorageSystem>();
            var clarke = em.SpawnEntity("MechClarkeBattery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            var bag = em.SpawnEntity(prototype, map.GridCoords);
            var unrelated = em.SpawnEntity("ClothingBackpack", map.GridCoords);
            var ore = em.SpawnEntity("SteelOre1", map.GridCoords);
            Assert.That(em.HasComponent<StorageComponent>(clarke), Is.False);
            Assert.That(slots.TryGetSlot(clarke, ClarkeOreMagnet.SlotId, out var slot), Is.True);
            Assert.That(slot!.Item, Is.Null);
            Assert.That(containers.Insert(unrelated, slot.ContainerSlot!), Is.False);
            Assert.That(mechs.TryInsert(clarke, pilot), Is.True);

            Toggle();
            Assert.That(Scan(), Is.Zero, "The magnet cannot be enabled without a bag.");
            Assert.That(containers.Insert(bag, slot.ContainerSlot!), Is.True);

            var mech = em.GetComponent<MechComponent>(clarke);
            var bagStorage = em.GetComponent<StorageComponent>(bag);
            Assert.That(bagStorage.Grid[0].Right, Is.EqualTo(right));
            Assert.That(bagStorage.Grid[0].Top, Is.EqualTo(top));
            Assert.That(mech.EquipmentContainer.ContainedEntities, Is.Empty);
            Assert.That(mech.MaxEquipmentAmount, Is.EqualTo(2));
            Assert.That(Scan(), Is.Zero, "Installing a bag does not switch the magnet on.");
            Toggle();
            Assert.That(Scan(), Is.EqualTo(range));
            Assert.That(storageSystem.Insert(bag, ore, out _), Is.True);
            Assert.That(bagStorage.Container.Contains(ore), Is.True);

            Assert.That(containers.Remove(bag, slot.ContainerSlot!), Is.True);
            Assert.That(Scan(), Is.Zero);
            Assert.That(bagStorage.Container.Contains(ore), Is.True, "Removing the bag must preserve its contents.");
            Assert.That(containers.Insert(bag, slot.ContainerSlot!), Is.True);
            mechs.BreakMech(clarke);
            Assert.That(slot.Item, Is.Null, "A broken mech must return the loaded bag.");
            Assert.That(bagStorage.Container.Contains(ore), Is.True);

            float Scan()
            {
                var query = new ClarkeOreMagnetQueryEvent(bag);
                em.EventBus.RaiseLocalEvent(clarke, ref query);
                return query.Range;
            }

            void Toggle() => em.EventBus.RaiseLocalEvent(clarke, new MechToggleCargoMagnetEvent { Performer = pilot });
        });
        await pair.CleanReturnAsync();
    }
}
