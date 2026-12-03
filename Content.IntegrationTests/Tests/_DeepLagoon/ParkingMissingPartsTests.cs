using System;
using System.Linq;
using System.Reflection;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Shared.Construction.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingMissingPartsTests
{
    [Test]
    public async Task RequiredInstalledComponentSurvivesFilteringWhileIdenticalLooseCargoIsExcluded()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.RunMapInit(map.Grid, entities.GetComponent<MetaDataComponent>(map.Grid));
            var parking = entities.System<ParkingSystem>();
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            // Model machinery built by the player after purchasing the hull.
            var uid = entities.SpawnEntity("IndustrialFurnaceEconomyCompact", map.GridCoords);
            var machine = entities.GetComponent<MachineComponent>(uid);
            var board = entities.GetComponent<MachineBoardComponent>(machine.BoardContainer.ContainedEntities.Single());
            board.TagRequirements["MatterBinEconomy1"] = new GenericPartInfo { Amount = 1, DefaultPrototype = "MatterBinEconomy1" };
            var installed = entities.SpawnEntity("MatterBinEconomy1", map.GridCoords);
            Assert.That(entities.System<SharedContainerSystem>().Insert(installed, machine.PartContainer), Is.True);
            var loose = entities.SpawnEntity("MatterBinEconomy1", map.GridCoords);
            var excluded = parking.ExcludedEntities(map.Grid);
            Assert.That(excluded, Does.Not.Contain(installed), "A required solution-container part must remain installed.");
            Assert.That(excluded, Does.Contain(loose), "Installing one part must not permit identical prohibited loose cargo.");
            var restored = parking.LoadSnapshot(parking.FilteredSnapshot(map.Grid));
            var restoredMachine = entities.EntityQuery<MachineComponent, TransformComponent>(true)
                .Single(e => e.Item2.GridUid == restored).Item1;
            Assert.That(restoredMachine.PartContainer.ContainedEntities.Count(part =>
                entities.GetComponent<MetaDataComponent>(part).EntityPrototype?.ID == "MatterBinEconomy1"), Is.EqualTo(1));
            entities.DeleteEntity(restored);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LegacyMachineWithBoardAndPartialPartsGetsCompleteKitWithoutDuplicatingExistingParts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.RunMapInit(map.Grid, entities.GetComponent<MetaDataComponent>(map.Grid));
            var machine = entities.SpawnEntity("IndustrialFurnaceEconomyCompact", map.GridCoords);
            var parts = entities.GetComponent<MachineComponent>(machine).PartContainer;
            string Prototype(EntityUid uid) => entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID;
            var complete = parts.ContainedEntities.Select(Prototype).ToArray();
            Assert.That(complete.Count(id => id == "ElectromagnetEconomy1"), Is.EqualTo(2));
            Assert.That(complete.Count(id => id == "ArmorPlateEconomy3"), Is.EqualTo(1));
            foreach (var part in parts.ContainedEntities.ToArray())
                if (Prototype(part) is "ElectromagnetEconomy1" or "ArmorPlateEconomy3")
                    entities.DeleteEntity(part);
            Assert.That(parts.ContainedEntities, Has.Count.EqualTo(4), "Match the partial kit in the affected saved furnace.");
            var parking = entities.System<ParkingSystem>();
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            var yaml = parking.SerializeSnapshot(map.Grid);
            entities.DeleteEntity(map.Grid);
            var grid = parking.LoadSnapshot(yaml);
            var restored = entities.EntityQuery<MachineComponent, TransformComponent>(true)
                .Single(e => e.Item2.GridUid == grid).Item1;
            Assert.That(restored.PartContainer.ContainedEntities.Select(Prototype), Is.EquivalentTo(complete));
            var firstParts = restored.PartContainer.ContainedEntities.ToArray();
            var firstBoards = restored.BoardContainer.ContainedEntities.ToArray();
            var restore = typeof(ConstructionSystem).GetMethod("RestoreMachineParts", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (var i = 0; i < 2; i++) restore.Invoke(entities.System<ConstructionSystem>(), new object[] { restored.Owner });
            Assert.That(restored.PartContainer.ContainedEntities, Is.EquivalentTo(firstParts));
            Assert.That(restored.BoardContainer.ContainedEntities, Is.EquivalentTo(firstBoards));
            entities.DeleteEntity(grid);
        });
        await pair.CleanReturnAsync();
    }
}
