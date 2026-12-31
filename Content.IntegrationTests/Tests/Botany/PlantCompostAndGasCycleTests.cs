using System;
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantCompostAndGasCycleTests
{
    [TestPrototypes]
    private const string GasProducer = @"
- type: entity
  id: BotanyCycleTestTomato
  parent: TomatoPlants
  components:
  - type: Plant
    potency: 100
  - type: PlantConsumeExudeGas
    exudeGasses:
      Nitrium: 0.0125
    consumeGasses:
      Oxygen: 0.5
";

    [Test]
    public async Task CompostDoesNotGenerateAdditionalGasCycles()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var atmosphere = e.System<AtmosphereSystem>();
            atmosphere.SetSafeGridAtmosphere(map.Grid.Owner);
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var tile = e.System<SharedTransformSystem>().GetGridTilePositionOrDefault(tray);
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = 293.15f };
            air.SetMoles(Gas.Oxygen, 100f);
            atmosphere.SetInitialTileAtmosphere(map.Grid.Owner, [tile], air);
            var plant = e.SpawnEntity("BotanyCycleTestTomato", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var actual = atmosphere.GetContainingMixture(plant, true)!;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var fruit = e.SpawnEntity("FoodTomato", map.GridCoords);
            var compost = new CompostingProduceAttemptEvent((fruit, e.GetComponent<ProduceComponent>(fruit)), user);
            holder.LastCycle = pair.Server.Timing.CurTime - holder.CycleDelay;
            var baseline = holder.LastCycle;
            e.EventBus.RaiseLocalEvent(tray, ref compost);
            Assert.That(holder.LastCycle, Is.GreaterThan(baseline), "Paid compost still forces its native update.");
            Assert.That(actual.GetMoles(Gas.Nitrium), Is.Zero, "A compost application is not another 15-second gas cycle.");
            Assert.That(actual.GetMoles(Gas.Oxygen), Is.EqualTo(100f));
            holder.LastCycle = pair.Server.Timing.CurTime - holder.CycleDelay;
            e.System<PlantSystem>().UpdatePlant(plant);
            Assert.That(actual.GetMoles(Gas.Nitrium), Is.EqualTo(1.25f).Within(.0001f));
            Assert.That(actual.GetMoles(Gas.Oxygen), Is.EqualTo(99.5f).Within(.0001f));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FullSoilOnlyForcesUpdateWhenNutritionCanActuallyBeAccepted(bool nutritionFull)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var trays = e.System<PlantTraySystem>();
            trays.PlantingPlantInTray(tray, plant);
            var trayData = e.GetComponent<PlantTrayComponent>(tray);
            trays.AdjustNutrient(tray, nutritionFull ? 100f : -50f);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(tray, trayData.SoilSolutionName, out var soil, out var contents), Is.True);
            solutions.TryAddReagent(soil!.Value, "Water", contents!.AvailableVolume, out _);
            Assert.That(contents.AvailableVolume, Is.EqualTo(FixedPoint2.Zero));
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.LastCycle = pair.Server.Timing.CurTime - TimeSpan.FromSeconds(1);
            var baseline = holder.LastCycle;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var fruit = e.SpawnEntity("FoodTomato", map.GridCoords);
            var compost = new CompostingProduceAttemptEvent((fruit, e.GetComponent<ProduceComponent>(fruit)), user);
            e.EventBus.RaiseLocalEvent(tray, ref compost);
            Assert.That(holder.LastCycle != baseline, Is.EqualTo(!nutritionFull));
            Assert.That(e.IsQueuedForDeletion(fruit), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OneFruitCannotFeedTwoTraysBeforeDeletion()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var first = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var second = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            trays.AdjustNutrient(first, -50f);
            trays.AdjustNutrient(second, -50f);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var fruit = e.SpawnEntity("FoodTomato", map.GridCoords);
            var produce = e.GetComponent<ProduceComponent>(fruit);
            var firstUse = new CompostingProduceAttemptEvent((fruit, produce), user);
            e.EventBus.RaiseLocalEvent(first, ref firstUse);
            Assert.That(e.IsQueuedForDeletion(fruit), Is.True);
            Assert.That(e.GetComponent<PlantTrayComponent>(first).NutritionLevel, Is.GreaterThan(50f));
            var secondUse = new CompostingProduceAttemptEvent((fruit, produce), user);
            e.EventBus.RaiseLocalEvent(second, ref secondUse);
            Assert.That(e.GetComponent<PlantTrayComponent>(second).NutritionLevel, Is.EqualTo(50f));
        });
        await pair.CleanReturnAsync();
    }
}
