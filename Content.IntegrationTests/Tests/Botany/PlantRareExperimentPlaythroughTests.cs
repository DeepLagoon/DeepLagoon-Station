using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantRareExperimentPlaythroughTests
{
    // A real, stable experimental atmosphere and the ordinary plant/soil systems.
    // No shortened rules, direct health writes, forced growth or extra endurance.
    [TestCase(0, false)]
    [TestCase(1, false)]
    [TestCase(2, true)]
    public async Task HyperzineCoffeeNeedsActiveCombinedTreatment(int treatment, bool expectSuccess)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("DeepLagoonCoffeePlant", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);
            var atmos = e.System<AtmosphereSystem>();
            atmos.SetSafeGridAtmosphere(map.Grid.Owner);
            var gas = new GasMixture(Atmospherics.CellVolume) { Temperature = 293.15f };
            var moles = 420f * gas.Volume / (Atmospherics.R * gas.Temperature);
            gas.SetMoles(Gas.NitrousOxide, moles * 0.6f);
            gas.SetMoles(Gas.Nitrogen, moles * 0.4f);
            atmos.SetInitialTileAtmosphere(map.Grid.Owner,
                [e.System<SharedTransformSystem>().GetGridTilePositionOrDefault(tray)], gas);
            var actual = atmos.GetContainingMixture(plant, true, true)!;
            Assert.That(actual.Pressure, Is.GreaterThanOrEqualTo(400));
            Assert.That(actual.GetMoles(Gas.NitrousOxide) / actual.TotalMoles, Is.GreaterThanOrEqualTo(0.5f));
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;
            holder.NextUpdate = TimeSpan.MaxValue;
            try
            {
                // Begin observing at time zero with no growth cycle yet.
                trays.Update(0);
                for (var seconds = 3; seconds <= 180; seconds += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
                    if (treatment >= 1)
                        Assert.That(solutions.TryAddReagent(soil!.Value, "Dylovene", 1), Is.True);
                    if (treatment >= 2)
                        Assert.That(solutions.TryAddReagent(soil!.Value, "Vitamin", 1), Is.True);
                    trays.Update(0);
                    if (seconds % 15 == 0)
                        plants.UpdatePlant(plant);
                    experiments.Update(0);
                    if (seconds < 180)
                        Assert.That(data.PlantEntity, Is.EqualTo(plant), "The full exposure must not be skipped.");
                    if (holder.Dead)
                    {
                        Assert.That(expectSuccess, Is.False, "Two normal treatments must sustain this experiment.");
                        break;
                    }
                }
                if (expectSuccess)
                {
                    Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                    Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                        Is.EqualTo("DLHyperzineCoffeePlants"));
                    Assert.That(e.GetComponent<PlantHolderComponent>(data.PlantEntity.Value).Dead, Is.False);
                    var chemicals = e.GetComponent<PlantChemicalsComponent>(data.PlantEntity.Value);
                    Assert.That(chemicals.Chemicals.Any(entry => entry.Key.Id == "Stimulants"), Is.True);
                }
                else
                {
                    Assert.That(data.PlantEntity, Is.EqualTo(plant));
                    Assert.That(holder.Dead, Is.True, "Untreated or Dylovene-only coffee must not survive the full stress.");
                }
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task StandardBoozeOMatNothingBottleContainsExactlyOneFullMimanaExperiment()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("BananaPlants", map.GridCoords);
            var bottle = e.SpawnEntity("DrinkBottleOfNothingFull", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetRefillableSolution(tray, out var soil, out _), Is.True);
            Assert.That(solutions.TryGetSolution(bottle, "drink", out var drink), Is.True);
            var nothing = new ReagentId("Nothing", null);
            Assert.That(drink!.Value.Comp.Solution.GetReagentQuantity(nothing), Is.EqualTo(FixedPoint2.New(100)));
            // The regular tray's refill limit is 50. Transfer two actual stock
            // bottle portions, not a synthetic addition of the Nothing reagent.
            for (var i = 0; i < 2; i++)
            {
                var portion = solutions.SplitSolution(drink.Value, FixedPoint2.New(50));
                Assert.That(portion.GetReagentQuantity(nothing), Is.EqualTo(FixedPoint2.New(50)));
                Assert.That(solutions.TryTransferSolution(soil!.Value, portion, FixedPoint2.New(50)), Is.True);
            }
            Assert.That(drink.Value.Comp.Solution.Volume, Is.EqualTo(FixedPoint2.Zero));
            var atmos = e.System<AtmosphereSystem>();
            atmos.SetSafeGridAtmosphere(map.Grid.Owner);
            var gas = new GasMixture(Atmospherics.CellVolume) { Temperature = 293.15f };
            gas.SetMoles(Gas.Nitrogen, 101f * gas.Volume / (Atmospherics.R * gas.Temperature));
            atmos.SetInitialTileAtmosphere(map.Grid.Owner,
                [e.System<SharedTransformSystem>().GetGridTilePositionOrDefault(tray)], gas);
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;
            holder.NextUpdate = TimeSpan.MaxValue;
            try
            {
                for (var seconds = 3; seconds <= 300; seconds += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
                    trays.Update(0);
                    if (seconds % 15 == 0)
                        plants.UpdatePlant(plant);
                    experiments.Update(0);
                    if (seconds < 300)
                    {
                        Assert.That(data.PlantEntity, Is.EqualTo(plant), "Pouring is not the same as metabolizing.");
                        Assert.That(holder.Dead, Is.False);
                    }
                }
                Assert.That(soil!.Value.Comp.Solution.GetReagentQuantity(nothing), Is.EqualTo(FixedPoint2.Zero));
                Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("MimanaPlants"));
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }
}
