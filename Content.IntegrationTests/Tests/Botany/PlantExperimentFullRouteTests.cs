using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentFullRouteTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task EmptyTrayBloodRouteUsesFullBudgetAndRejectsSamePassNutritionInterruption(bool interrupt)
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
            var tray = e.SpawnEntity("HydroponicsTrayEmpty", map.GridCoords);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(data.NutritionLevel, Is.Zero);
            trays.AdjustWater(tray, 100);
            var plant = e.SpawnEntity("TomatoPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.NextUpdate = TimeSpan.MaxValue;
            SetSafeAir(e, map.Grid.Owner, tray);
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;

            AnalyzerExperimentReading Reading()
            {
                var buffer = new List<AnalyzerExperimentReading>();
                var query = new PlantExperimentReadingsQueryEvent(buffer);
                e.EventBus.RaiseLocalEvent(plant, ref query);
                return buffer.Single(x => x.Kind == PlantExperimentKind.Blood);
            }

            try
            {
                // Initial normal tray sample; start counting time only through observation.
                var ev = new TrayUpdateEvent();
                e.EventBus.RaiseLocalEvent(tray, ref ev);
                Assert.That(solutions.TryAddReagent(soil!.Value, "Blood", 100), Is.True);
                for (var seconds = 3; seconds <= 300; seconds += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
                    if (interrupt && seconds == 300)
                    {
                        // Set the lawful edge before processing the 100th unit.
                        // Then two native reagents raise above 5 and lower below
                        // it, all before the experiment's next system Update.
                        trays.AdjustNutrient(tray, 5 - data.NutritionLevel);
                        Assert.That(solutions.TryAddReagent(soil.Value, "Nutriment", 1), Is.True);
                        Assert.That(solutions.TryAddReagent(soil.Value, "THC", 1), Is.True);
                    }

                    trays.UpdateReagents(tray);
                    e.EventBus.RaiseLocalEvent(tray, ref ev);
                    if (seconds % 15 == 0)
                        plants.UpdatePlant(plant);
                    if (seconds == 297)
                    {
                        var reading = Reading();
                        Assert.That(reading.CompletedCount, Is.EqualTo(99));
                        Assert.That(reading.ElapsedSeconds, Is.EqualTo(297));
                        Assert.That(reading.Queued, Is.False);
                    }
                    experiments.Update(0);
                    if (seconds < 300 || interrupt)
                    {
                        Assert.That(data.PlantEntity, Is.EqualTo(plant));
                        Assert.That(holder.Dead, Is.False);
                    }
                }
                if (interrupt)
                {
                    Assert.That(data.NutritionLevel, Is.LessThanOrEqualTo(5), "Final condition is valid but interrupted.");
                    Assert.That(Reading().CompletedCount, Is.Zero);
                    Assert.That(Reading().ElapsedSeconds, Is.Zero);
                    Assert.That(Reading().Queued, Is.False);
                }
                else
                {
                    Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                    Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                        Is.EqualTo("BloodTomatoPlants"));
                    Assert.That(e.GetComponent<PlantChemicalsComponent>(data.PlantEntity.Value).SpeciesVariant, Is.Not.Null);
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
    public async Task FullPoisonExperimentUsesExistingPestKillerAndFoodWithoutNewChemistry()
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
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);
            // Stock pesticide is consumed without effect in an empty tray.
            // Prepare the soil only after planting the live death nettle.
            Assert.That(solutions.TryAddReagent(soil!.Value, "PestKiller", 1), Is.True);
            trays.UpdateReagents(tray);
            Assert.That(data.ToxinLevel, Is.Zero);
            var plant = e.SpawnEntity("DeathNettlePlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.NextUpdate = TimeSpan.MaxValue;
            SetSafeAir(e, map.Grid.Owner, tray);
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;
            try
            {
                // The ordinary five soil updates per growth cycle both poison
                // and feed the living plant. Toxin uptake makes the 25-unit
                // empty-tray estimate invalid; first eligible sample is at 90s.
                // Then require the full uninterrupted 180s at native cadence.
                const int preparationSeconds = 90;
                const int exposureSeconds = 180;
                for (var seconds = 3; seconds <= preparationSeconds + exposureSeconds; seconds += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
                    // All three are ordinary reagents, not a health override.
                    Assert.That(solutions.TryAddReagent(soil.Value, "PestKiller", 1), Is.True);
                    Assert.That(solutions.TryAddReagent(soil.Value, "Nutriment", 1), Is.True);
                    Assert.That(solutions.TryAddReagent(soil.Value, "Vitamin", 1), Is.True);
                    trays.UpdateReagents(tray);
                    var ev = new TrayUpdateEvent();
                    e.EventBus.RaiseLocalEvent(tray, ref ev);
                    if (seconds % 15 == 0)
                    {
                        if (seconds < preparationSeconds)
                            Assert.That(data.ToxinLevel, Is.LessThan(90));
                        else
                            Assert.That(data.ToxinLevel, Is.GreaterThanOrEqualTo(90));
                        plants.UpdatePlant(plant);
                        if (seconds == preparationSeconds)
                            Assert.That(holder.Health, Is.LessThan(e.GetComponent<PlantComponent>(plant).Endurance),
                                "The ordinary toxin damage must run during preparation.");
                    }
                    experiments.Update(0);
                    if (seconds < preparationSeconds + exposureSeconds)
                    {
                        Assert.That(data.PlantEntity, Is.EqualTo(plant));
                        Assert.That(holder.Dead, Is.False);
                    }
                }
                Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("DLPoisonDeathNettlePlants"));
                Assert.That(e.GetComponent<PlantChemicalsComponent>(data.PlantEntity.Value).SpeciesVariant, Is.Not.Null);
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    private static void SetSafeAir(IEntityManager e, EntityUid grid, EntityUid tray)
    {
        var atmos = e.System<AtmosphereSystem>();
        atmos.SetSafeGridAtmosphere(grid);
        var gas = new GasMixture(Atmospherics.CellVolume) { Temperature = 293f };
        gas.SetMoles(Gas.Nitrogen, 101f * gas.Volume / (Atmospherics.R * gas.Temperature));
        atmos.SetInitialTileAtmosphere(grid, [e.System<SharedTransformSystem>().GetGridTilePositionOrDefault(tray)], gas);
    }
}
