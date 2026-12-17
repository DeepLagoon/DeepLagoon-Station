using Content.Server.Mech.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ClarkeOreTests
{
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
