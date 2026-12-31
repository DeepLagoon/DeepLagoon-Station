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
public sealed class PlantEnvironmentalExperimentTests
{
    [Test]
    public async Task EnduranceChangesCannotFakeRecoveryButRealRecoveriesSurviveGeneChanges()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var holders = e.System<PlantHolderSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("AmbrosiaVulgarisPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            holder.NextUpdate = TimeSpan.MaxValue;
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);

            void Observe()
            {
                var ev = new TrayUpdateEvent();
                e.EventBus.RaiseLocalEvent(tray, ref ev);
                experiments.Update(0);
            }

            void Wound()
            {
                holders.AdjustsHealth(plant, 10 - holder.Health);
                Observe();
            }

            void Heal()
            {
                // Both are real plant treatments. Native soil metabolism removes
                // one unit per reagent per tray cycle, restoring 2.5 health.
                Assert.That(solutions.TryAddReagent(soil!.Value, "Dylovene", 34), Is.True);
                Assert.That(solutions.TryAddReagent(soil.Value, "Vitamin", 34), Is.True);
                for (var i = 0; i < 34; i++)
                {
                    trays.UpdateReagents(tray);
                    Observe();
                }
            }

            Wound();
            Heal(); // first real recovery
            Assert.That(data.PlantEntity, Is.EqualTo(plant));

            for (var i = 0; i < 3; i++)
            {
                Wound();
                // This is the native endurance mutation API; clamping health is
                // also what the analyzer does when replacing a living gene.
                plants.AdjustEndurance(plant, -90);
                holders.AdjustsHealth(plant, 0);
                Assert.That(holder.Health, Is.EqualTo(10));
                Observe();
                Assert.That(data.PlantEntity, Is.EqualTo(plant), "A new denominator must not heal the plant.");
                plants.AdjustEndurance(plant, 90);
                Observe();
            }

            Heal(); // second real recovery, despite interrupted fake attempts
            Assert.That(data.PlantEntity, Is.EqualTo(plant));
            Wound();
            Heal(); // third real recovery
            Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
            Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                Is.EqualTo("AmbrosiaDeusPlants"));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RealColdGasAndVacuumHaveDistinctFullDurationRoutes(bool chili)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var atmos = e.System<AtmosphereSystem>();
            var transform = e.System<SharedTransformSystem>();
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity(chili ? "ChiliPlants" : "LilyPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start - holder.CycleDelay;

            // Real atmosphere API at the tray's actual tile; simulation is frozen
            // only to hold the test chamber gas stable over the full native clock.
            atmos.SetSafeGridAtmosphere(map.Grid.Owner);
            atmos.SetInitialTileAtmosphere(map.Grid.Owner, [transform.GetGridTilePositionOrDefault(tray)],
                new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.TCMB });
            var air = atmos.GetContainingMixture(plant, true)!;
            Assert.That(air.TotalMoles, Is.Zero);

            void Cycle(int seconds)
            {
                timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
                trays.Update(0);
                if (seconds % 15 == 0)
                    plants.UpdatePlant(plant);
                experiments.Update(0);
            }

            try
            {
                var last = chili ? 135 : 180;
                // Vacuum must never satisfy the chili experiment, even after it
                // has been exposed longer than the required native duration.
                for (var seconds = 0; seconds <= last; seconds += 3)
                {
                    Cycle(seconds);
                    if (chili || seconds < last)
                    {
                        Assert.That(data.PlantEntity, Is.EqualTo(plant), "Premature or wrong-atmosphere transition.");
                        Assert.That(holder.Dead, Is.False);
                        if (seconds == 165)
                            Assert.That(holder.Health, Is.GreaterThan(0f).And.LessThanOrEqualTo(64f),
                                "Twelve severe vacuum cycles cost at least 3 HP each even with maximum ordinary recovery.");
                    }
                }
                if (chili)
                {
                    Assert.That(data.PlantEntity, Is.EqualTo(plant));
                    // The negative vacuum test and positive cold experiment are independent.
                    // Do not require a single healthy chili to survive both stress budgets back to back.
                    e.DeleteEntity(plant);
                    plant = e.SpawnEntity("ChiliPlants", map.GridCoords);
                    trays.PlantingPlantInTray(tray, plant);
                    holder = e.GetComponent<PlantHolderComponent>(plant);
                    holder.LastCycle = timing.CurTime;
                    air.Temperature = 253f;
                    air.SetMoles(Gas.Nitrogen, 101f * air.Volume / (Atmospherics.R * air.Temperature));
                    // First actual cooled gas observation at 138 s. First
                    // scheduled growth after 120 seconds of cold is at 270 s.
                    for (var seconds = 138; seconds <= 270; seconds += 3)
                    {
                        Cycle(seconds);
                        if (seconds < 270)
                            Assert.That(data.PlantEntity, Is.EqualTo(plant));
                    }
                }
                Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo(chili ? "ChillyPlants" : "SpacemansTrumpetPlants"));
                Assert.That(e.GetComponent<PlantHolderComponent>(data.PlantEntity.Value).Dead, Is.False);
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoxadoneForcedColdCarePreservesHealingWithoutCommittingAnExperiment()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var atmos = e.System<AtmosphereSystem>();
            var transform = e.System<SharedTransformSystem>();
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("ChiliPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Health = 50;
            holder.Age = 4;
            holder.NextUpdate = TimeSpan.MaxValue;
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;

            atmos.SetSafeGridAtmosphere(map.Grid.Owner);
            atmos.SetInitialTileAtmosphere(map.Grid.Owner, [transform.GetGridTilePositionOrDefault(tray)],
                new GasMixture(Atmospherics.CellVolume) { Temperature = 253f });
            var air = atmos.GetContainingMixture(plant, true)!;
            air.SetMoles(Gas.Nitrogen, 101f * air.Volume / (Atmospherics.R * air.Temperature));
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);

            AnalyzerExperimentReading Reading()
            {
                var readings = new List<AnalyzerExperimentReading>();
                var query = new PlantExperimentReadingsQueryEvent(readings);
                e.EventBus.RaiseLocalEvent(plant, ref query);
                return readings.Single(r => r.Kind == PlantExperimentKind.Cold);
            }

            try
            {
                var trayTick = new TrayUpdateEvent();
                e.EventBus.RaiseLocalEvent(tray, ref trayTick);
                timing.TimeBase = (start + TimeSpan.FromSeconds(120), timing.CurTick);
                e.EventBus.RaiseLocalEvent(tray, ref trayTick);
                Assert.That(Reading().ElapsedSeconds, Is.EqualTo(120));
                Assert.That(Reading().Queued, Is.False);

                // Real chemistry: +5 healing then forced cold tick (-2, plus 0..4 natural healing).
                Assert.That(solutions.TryAddReagent(soil!.Value, "Cryoxadone", 1), Is.True);
                trays.UpdateReagents(tray);
                Assert.That(holder.Age, Is.LessThan(4), "The actual care/age effect must run.");
                Assert.That(holder.Health, Is.InRange(53f, 57f));
                Assert.That(holder.LastCycle, Is.EqualTo(timing.CurTime));
                Assert.That(Reading().ElapsedSeconds, Is.EqualTo(120));
                Assert.That(Reading().Queued, Is.False, "No forced care tick can commit the timed cold experiment.");
                experiments.Update(0);
                Assert.That(data.PlantEntity, Is.EqualTo(plant));

                timing.TimeBase = (start + TimeSpan.FromSeconds(135), timing.CurTick);
                plants.UpdatePlant(plant);
                experiments.Update(0);
                Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("ChillyPlants"));
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ActualSugarInfestationAndTreatmentCompleteKillerTomatoOnlyAfterUnbrokenExposure()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            e.System<AtmosphereSystem>().SetSafeGridAtmosphere(map.Grid.Owner);
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("BloodTomatoPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start - holder.CycleDelay;
            Assert.That(solutions.TryAddReagent(soil!.Value, "Sugar", 5), Is.True);

            try
            {
                // Five consumed sugar units raise pests to 10 through the stock
                // tray effects. Interrupt with real PestKiller at 150 seconds,
                // then re-infest by three more units of Sugar.
                for (var seconds = 0; seconds <= 465; seconds += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
                    Assert.That(solutions.TryAddReagent(soil.Value, "Dylovene", 1), Is.True);
                    Assert.That(solutions.TryAddReagent(soil.Value, "Vitamin", 1), Is.True);
                    if (seconds == 150)
                        Assert.That(solutions.TryAddReagent(soil.Value, "PestKiller", 1), Is.True);
                    if (seconds == 153)
                        Assert.That(solutions.TryAddReagent(soil.Value, "Sugar", 3), Is.True);
                    trays.Update(0);
                    if (seconds == 12 || seconds == 159)
                        Assert.That(data.PestLevel, Is.EqualTo(10));
                    if (seconds == 150)
                        Assert.That(data.PestLevel, Is.LessThan(10));
                    if (seconds % 15 == 0)
                        plants.UpdatePlant(plant);
                    experiments.Update(0);
                    if (seconds < 465)
                    {
                        Assert.That(data.PlantEntity, Is.EqualTo(plant), "Incomplete or interrupted infestation must not qualify.");
                        Assert.That(holder.Dead, Is.False, "Normal treatment must keep the actual plant alive.");
                    }
                }
                Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("KillerTomatoPlants"));
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }
}
