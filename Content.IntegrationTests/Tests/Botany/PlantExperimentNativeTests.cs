using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentNativeTests
{
    // Only the test clocks and reagent budget are shortened; the live ECS handlers,
    // solution consumption, native toxin damage, seed planting and species changes are real.
    [TestPrototypes]
    private const string TestRules = @"
- type: entity
  id: DLTestBloodExperimentSource
  parent: TomatoPlants
  components:
  - type: PlantData
    mutationPrototypes: [BloodTomatoPlants]
- type: plantExperimentRule
  id: DLTestBloodExperiment
  source: DLTestBloodExperimentSource
  target: BloodTomatoPlants
  kind: Blood
  threshold: 5
  durationSeconds: 0
  quantity: 2
- type: entity
  id: DLTestToxinExperimentSource
  parent: DeathNettlePlants
  components:
  - type: PlantData
    mutationPrototypes: [DLPoisonDeathNettlePlants]
- type: plantExperimentRule
  id: DLTestToxinExperiment
  source: DLTestToxinExperimentSource
  target: DLPoisonDeathNettlePlants
  kind: Toxin
  threshold: 90
  durationSeconds: 0.05
";

    [TestCase(false)]
    [TestCase(true)]
    public async Task NothingCountsOnlyProcessedWholeUnitsAndADeadOccupantCannotChange(bool killBeforeCommit)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("BananaPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);

            // No mutation from pouring; each normal tray metabolism consumes at most
            // one whole unit per reagent, regardless of the volume still in the soil.
            for (var batch = 0; batch < 10; batch++)
            {
                Assert.That(solutions.TryAddReagent(soil!.Value, "Nothing", 10), Is.True);
                experiments.Update(0);
                Assert.That(data.PlantEntity, Is.EqualTo(plant));
                for (var unit = 0; unit < 10; unit++)
                {
                    trays.UpdateReagents(tray);
                    if (batch == 9 && unit == 9)
                        break;
                    experiments.Update(0);
                    Assert.That(data.PlantEntity, Is.EqualTo(plant));
                }
            }

            Assert.That(soil!.Value.Comp.Solution.GetReagentQuantity(new ReagentId("Nothing", null)).Value, Is.Zero);
            if (killBeforeCommit)
                e.System<PlantHolderSystem>().KillPlant(plant);
            experiments.Update(0);
            if (killBeforeCommit)
            {
                Assert.That(data.PlantEntity, Is.EqualTo(plant));
                Assert.That(e.GetComponent<PlantHolderComponent>(plant).Dead, Is.True);
            }
            else
            {
                Assert.That(data.PlantEntity, Is.Not.Null.And.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID, Is.EqualTo("MimanaPlants"));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task InterruptedNutritionResetsBloodAndReplantedSeedKeepsTheExactLine()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var botany = e.System<BotanySystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("DLTestBloodExperimentSource", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var trayData = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetSolution(tray, trayData.SoilSolutionName, out var soil), Is.True);
            void Blood()
            {
                Assert.That(solutions.TryAddReagent(soil!.Value, "Blood", 1), Is.True);
                trays.UpdateReagents(tray);
                experiments.Update(0);
            }
            trays.AdjustNutrient(tray, 5 - trayData.NutritionLevel);
            Blood();
            trays.AdjustNutrient(tray, 1);
            // No other reagent is needed for an intervening observed nutrition breach.
            var trayTick = new TrayUpdateEvent();
            e.EventBus.RaiseLocalEvent(tray, ref trayTick);
            trays.AdjustNutrient(tray, -1);
            Blood();
            Assert.That(trayData.PlantEntity, Is.EqualTo(plant), "first unit from an interrupted exposure leaked");
            Blood();

            var tomato = trayData.PlantEntity!.Value;
            Assert.That(e.GetComponent<MetaDataComponent>(tomato).EntityPrototype!.ID, Is.EqualTo("BloodTomatoPlants"));
            var recipe = e.GetComponent<PlantChemicalsComponent>(tomato);
            var selected = recipe.SpeciesVariant;
            Assert.That(selected, Is.Not.Null);
            Assert.That(recipe.Chemicals.Count(x => x.Value.SpeciesOnly?.Id == "BloodTomatoPlants"), Is.EqualTo(1));
            Assert.That(recipe.Chemicals.Any(x => x.Key.Id == "Vitamin"), Is.True);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var seed = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(tomato), "BloodTomatoPlants",
                tomato, map.GridCoords, user);
            var tray2 = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plantEvent = new PlantingSeedAttemptEvent((seed, e.GetComponent<SeedComponent>(seed)), user);
            e.EventBus.RaiseLocalEvent(tray2, ref plantEvent);
            var replanted = e.GetComponent<PlantTrayComponent>(tray2).PlantEntity!.Value;
            var copy = e.GetComponent<PlantChemicalsComponent>(replanted);
            Assert.That(copy.SpeciesVariant, Is.EqualTo(selected));
            Assert.That(copy.Chemicals, Is.EquivalentTo(recipe.Chemicals));

            var oldFruit = e.EntityQuery<ProduceComponent>().Select(c => c.Owner).ToHashSet();
            var produceId = e.GetComponent<PlantDataComponent>(replanted).ProductPrototypes.Single();
            botany.SpawnGrownProduct(replanted, "BloodTomatoPlants", produceId, map.GridCoords, Vector2.Zero);
            var fruit = e.EntityQuery<ProduceComponent>().Single(c => !oldFruit.Contains(c.Owner) &&
                c.PlantProtoId?.Id == "BloodTomatoPlants");
            Assert.That(solutions.TryGetSolution(fruit.Owner, fruit.TargetSolution, out _, out var actual), Is.True);
            Assert.That(actual!.GetReagentQuantity(new ReagentId(selected!, null)).Value, Is.GreaterThan(0));
            Assert.That(e.GetComponent<PlantChemicalsComponent>(fruit.PlantData!.Value).SpeciesVariant, Is.EqualTo(selected));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ToxinsMeasuredBeforeNativeUptakeAndOnlyOnScheduledGrowth(bool missScheduledRequirement)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        EntityUid tray = default, plant = default;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            plant = e.SpawnEntity("DLTestToxinExperimentSource", map.GridCoords);
            var trays = e.System<PlantTraySystem>();
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.NextUpdate = TimeSpan.MaxValue;
            trays.AdjustToxin(tray, 90 - e.GetComponent<PlantTrayComponent>(tray).ToxinLevel);
            var health = holder.Health;
            holder.LastCycle = TimeSpan.FromSeconds(-100);
            e.System<PlantSystem>().UpdatePlant(plant);
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).ToxinLevel, Is.LessThan(90));
            Assert.That(holder.Health, Is.LessThan(health), "ordinary toxin damage must still apply");
            var trayTick = new TrayUpdateEvent();
            e.EventBus.RaiseLocalEvent(tray, ref trayTick);
        });
        await pair.RunTicksSync(16);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var c = e.GetComponent<PlantTrayComponent>(tray);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            if (missScheduledRequirement)
            {
                // Actually missing the pre-uptake threshold on a scheduled growth resets the timer.
                holder.LastCycle = TimeSpan.FromSeconds(-100);
                e.System<PlantSystem>().UpdatePlant(plant);
            }
            trays.AdjustToxin(tray, 90 - c.ToxinLevel);
            e.System<PlantSystem>().ForceUpdate(plant);
            experiments.Update(0);
            Assert.That(c.PlantEntity, Is.EqualTo(plant), "forced calls must not finish the timer");
            trays.AdjustToxin(tray, 90 - c.ToxinLevel);
            holder.LastCycle = TimeSpan.FromSeconds(-100);
            e.System<PlantSystem>().UpdatePlant(plant);
            experiments.Update(0);
            if (missScheduledRequirement)
                Assert.That(c.PlantEntity, Is.EqualTo(plant));
            else
            {
                Assert.That(e.GetComponent<MetaDataComponent>(c.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("DLPoisonDeathNettlePlants"));
                var q = e.GetComponent<PlantChemicalsComponent>(c.PlantEntity!.Value);
                Assert.That(q.Chemicals.Any(x => x.Key.Id == "SulfuricAcid"), Is.False);
                Assert.That(q.Chemicals.Any(x => x.Key.Id == "FluorosulfuricAcid"), Is.False);
                Assert.That(q.Chemicals.Count(x => x.Value.SpeciesOnly?.Id == "DLPoisonDeathNettlePlants"), Is.EqualTo(1));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HyperzineStressUsesBothGasConditionsAndCannotBeEarnedWhileSleepingOrForced()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("DeepLagoonCoffeePlant", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var experiments = e.System<PlantExperimentSystem>();
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var native = PlantOperationalStats.Native(e.GetComponent<PlantComponent>(plant));
            var gas = new GasMixture(2500) { Temperature = 293.15f };
            var tick = new PlantGrowEvent(tray, native, ScheduledCycle: true);
            var before = holder.Health;
            gas.SetMoles(Gas.NitrousOxide, 5);
            Assert.That(gas.Pressure, Is.LessThan(400));
            Assert.That(experiments.TryHyperzineStress(plant, tick, native, gas), Is.False);
            gas.SetMoles(Gas.NitrousOxide, 490);
            gas.SetMoles(Gas.Nitrogen, 510);
            Assert.That(gas.Pressure, Is.GreaterThan(400));
            Assert.That(experiments.TryHyperzineStress(plant, tick, native, gas), Is.False);
            gas.SetMoles(Gas.NitrousOxide, 510);
            Assert.That(experiments.TryHyperzineStress(plant, tick with { ScheduledCycle = false }, native, gas), Is.False);
            var sleeping = native with { AppliedSelectorState = true, SleepWithoutWater = true };
            Assert.That(experiments.TryHyperzineStress(plant, tick, sleeping, gas), Is.False);
            Assert.That(holder.Health, Is.EqualTo(before));
            Assert.That(experiments.TryHyperzineStress(plant, tick, native, gas), Is.True);
            Assert.That(before - holder.Health, Is.EqualTo(18f));
        });
        await pair.CleanReturnAsync();
    }
}
