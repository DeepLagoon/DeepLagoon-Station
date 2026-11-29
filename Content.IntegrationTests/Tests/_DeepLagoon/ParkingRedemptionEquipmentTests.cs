using System;
using System.Linq;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Server.Materials;
using Content.Shared._Crescent.ShipShields;
using Content.Shared.Construction.Components;
using Content.Shared.Materials;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingRedemptionEquipmentTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task BothRedemptionChoicesUseTheSameSnapshotWithoutMutatingIt(bool preserveUpgrades)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings());
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.RunMapInit(map.Grid, entities.GetComponent<MetaDataComponent>(map.Grid));
            var stockShield = entities.SpawnEntity("ShieldGeneratorMedium", map.GridCoords);
            var lathe = entities.SpawnEntity("Autolathe", map.GridCoords);
            var parking = entities.System<ParkingSystem>();
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            entities.DeleteEntity(stockShield);
            var upgradedShield = entities.SpawnEntity("ShieldGenerator", map.GridCoords);
            var sourceShield = entities.GetComponent<ShipShieldEmitterComponent>(upgradedShield);
            sourceShield.Damage = 321;
            sourceShield.HealPerSecond = 777;
            var construction = entities.System<ConstructionSystem>();
            foreach (var part in construction.GetAllParts(lathe).Where(p => p.Part.PartType == "Manipulator").ToArray())
                entities.DeleteEntity(part.Part.Owner);
            var upgradedPart = entities.SpawnEntity("PicoManipulatorStockPart", map.GridCoords);
            Assert.That(entities.System<SharedContainerSystem>().Insert(upgradedPart,
                entities.GetComponent<MachineComponent>(lathe).PartContainer), Is.True);
            construction.RefreshParts(lathe, entities.GetComponent<MachineComponent>(lathe));
            var storage = entities.GetComponent<MaterialStorageComponent>(lathe);
            Assert.That(entities.System<MaterialStorageSystem>().TryChangeMaterialAmount(lathe, "Steel", 1234,
                storage, localOnly: true), Is.True);

            var snapshot = parking.FilteredSnapshot(map.Grid, preserveUpgrades: true);
            var restored = parking.LoadSnapshot(snapshot);
            parking.PrepareRedemptionEquipment(restored, preserveUpgrades);
            var loadedLathe = entities.EntityQuery<MachineComponent, TransformComponent>(true)
                .Single(e => e.Item2.GridUid == restored &&
                    entities.GetComponent<MetaDataComponent>(e.Item1.Owner).EntityPrototype?.ID == "Autolathe").Item1;
            var manipulators = construction.GetAllParts(loadedLathe.Owner).Where(p => p.Part.PartType == "Manipulator").ToArray();
            Assert.That(manipulators, Is.Not.Empty);
            if (preserveUpgrades)
                Assert.That(manipulators.Select(p => p.Part.Rating), Is.All.GreaterThan(1));
            else
                Assert.That(manipulators.Select(p => p.Part.Rating), Is.All.EqualTo(1));
            var shield = entities.EntityQuery<ShipShieldEmitterComponent, TransformComponent>(true)
                .Single(e => e.Item2.GridUid == restored).Item1.Owner;
            Assert.That(entities.GetComponent<MetaDataComponent>(shield).EntityPrototype?.ID,
                Is.EqualTo(preserveUpgrades ? "ShieldGenerator" : "ShieldGeneratorMedium"));
            if (preserveUpgrades)
            {
                var emitter = entities.GetComponent<ShipShieldEmitterComponent>(shield);
                Assert.That(emitter.Damage, Is.EqualTo(321), "Full redemption retains the saved emitter state instead of spawning a replacement.");
                Assert.That(emitter.HealPerSecond, Is.EqualTo(777));
            }
            Assert.That(entities.GetComponent<MaterialStorageComponent>(loadedLathe.Owner).Storage, Is.Empty,
                "Materials paid at storage time cannot reappear under either redemption policy.");
            Assert.That(entities.GetComponent<MetaDataComponent>(upgradedShield).EntityPrototype?.ID, Is.EqualTo("ShieldGenerator"));
            Assert.That(entities.EntityExists(upgradedPart), Is.True);
            Assert.That(storage.Storage["Steel"], Is.EqualTo(1234));
            entities.DeleteEntity(restored);

            // An unsuccessful standard redemption must leave the durable premium snapshot intact.
            var retry = parking.LoadSnapshot(snapshot);
            var retryShield = entities.EntityQuery<ShipShieldEmitterComponent, TransformComponent>(true)
                .Single(e => e.Item2.GridUid == retry).Item1.Owner;
            Assert.That(entities.GetComponent<MetaDataComponent>(retryShield).EntityPrototype?.ID, Is.EqualTo("ShieldGenerator"));
            var retryLathe = entities.EntityQuery<MachineComponent, TransformComponent>(true)
                .Single(e => e.Item2.GridUid == retry &&
                    entities.GetComponent<MetaDataComponent>(e.Item1.Owner).EntityPrototype?.ID == "Autolathe").Item1.Owner;
            Assert.That(construction.GetAllParts(retryLathe).Where(p => p.Part.PartType == "Manipulator")
                .Select(p => p.Part.Rating), Is.All.GreaterThan(1));
            entities.DeleteEntity(retry);
        });
        await pair.CleanReturnAsync();
    }
}
