using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantDormancyGasCycleTests
{
    [TestPrototypes]
    private const string GasProducer = @"
- type: entity
  id: DormancyGasTestTomato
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

    [TestCase("water")]
    [TestCase("nutrition")]
    [TestCase("heat")]
    [TestCase("pressure")]
    public async Task SleepingPlantDoesNotExchangeGasesUntilItActuallyWakes(string stress)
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
            var plant = e.SpawnEntity("DormancyGasTestTomato", map.GridCoords);
            var trays = e.System<PlantTraySystem>();
            trays.PlantingPlantInTray(tray, plant);
            var actual = atmosphere.GetContainingMixture(plant, true)!;
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var genes = e.GetComponent<PlantComponent>(plant);
            var growth = e.GetComponent<PlantGrowthComponent>(plant);
            var native = PlantOperationalStats.Native(genes, growth);
            // The owned unique trait's projection is supplied by the actual growth
            // system in gameplay; all environmental/dormancy/gas processing below
            // runs through native ECS events and a real simulated tile.
            var selected = native with { AppliedSelectorState = true, SleepWithoutWater = true };
            void Cycle(PlantOperationalStats stats)
            {
                var grow = new PlantGrowEvent(tray, stats, ScheduledCycle: true);
                e.EventBus.RaiseLocalEvent(plant, ref grow);
            }

            // Healthy, ordinary plant emits and consumes exactly as before.
            Cycle(native);
            Assert.That(actual.GetMoles(Gas.Nitrium), Is.EqualTo(1.25f).Within(.0001f));
            Assert.That(actual.GetMoles(Gas.Oxygen), Is.EqualTo(99.5f).Within(.0001f));
            actual.SetMoles(Gas.Nitrium, 0f);
            actual.SetMoles(Gas.Oxygen, 100f);

            switch (stress)
            {
                case "water": trays.AdjustWater(tray, -100f); break;
                case "nutrition": trays.AdjustNutrient(tray, -100f); break;
                case "heat": actual.Temperature = 350f; break;
                case "pressure": actual.SetMoles(Gas.Oxygen, 250f); break;
            }

            var before = actual.GetMoles(Gas.Oxygen);
            var age = holder.Age;
            for (var i = 0; i < 3; i++)
            {
                Cycle(selected);
                Assert.That(e.GetComponent<PlantDormancyComponent>(plant).Sleeping, Is.True);
                Assert.That(holder.Age, Is.EqualTo(age));
                Assert.That(actual.GetMoles(Gas.Oxygen), Is.EqualTo(before).Within(.0001f));
                Assert.That(actual.GetMoles(Gas.Nitrium), Is.Zero);
            }

            // The very first healthy scheduled cycle should resume gas exchange;
            // it must not pay accumulated production from the sleeping interval.
            trays.AdjustWater(tray, 100f);
            trays.AdjustNutrient(tray, 100f);
            actual.Temperature = 293.15f;
            actual.SetMoles(Gas.Oxygen, 100f);
            Cycle(selected);
            Assert.That(e.GetComponent<PlantDormancyComponent>(plant).Sleeping, Is.False);
            Assert.That(actual.GetMoles(Gas.Nitrium), Is.EqualTo(1.25f).Within(.0001f));
            Assert.That(actual.GetMoles(Gas.Oxygen), Is.EqualTo(99.5f).Within(.0001f));
        });
        await pair.CleanReturnAsync();
    }
}
