using System.Linq;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Robust.Shared.Reflection;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class AdminGhostStorageTests
{
    [Test]
    public async Task AdminGhostBagKeepsTheInventoryInterfaceAndItsTools()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var ghost = entities.SpawnEntity("AdminObserver", map.GridCoords);
            Assert.That(entities.System<InventorySystem>().TryGetSlotEntity(ghost, "back", out var bag), Is.True);
            Assert.That(entities.GetComponent<MetaDataComponent>(bag!.Value).EntityPrototype!.ID,
                Is.EqualTo("ClothingBackpackSatchelHolding"));
            var storage = entities.GetComponent<StorageComponent>(bag.Value);
            Assert.That(storage.Container.ContainedEntities.Select(uid =>
                    entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID),
                Is.SupersetOf(new[] { "MapperRCD", "Omnitool", "WeaponForceGunAdmin", "DoorRemoteAll", "BluespaceBeaker" }));
        });
        await pair.Client.WaitAssertion(() =>
        {
            var reflection = pair.Client.ResolveDependency<IReflectionManager>();
            Assert.That(reflection.LooseGetType("StorageBoundUserInterface"),
                Is.EqualTo(typeof(Content.Client.Storage.StorageBoundUserInterface)));
            Assert.That(reflection.LooseGetType("PersonalStorageTerminalBoundUserInterface"),
                Is.EqualTo(typeof(Content.Client._DeepLagoon.PersonalStorage.PersonalStorageTerminalBoundUserInterface)));
        });
        await pair.CleanReturnAsync();
    }
}
