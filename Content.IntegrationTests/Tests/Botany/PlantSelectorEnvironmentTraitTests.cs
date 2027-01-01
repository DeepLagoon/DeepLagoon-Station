using System;
using System.Threading.Tasks;
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorEnvironmentTraitTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: selector-environment-test-tray
  components:
  - type: PlantTray
- type: entity
  id: selector-environment-growth-test
  components:
  - type: Plant
    lifespan: 100
    maturation: 10
    production: 3
  - type: PlantHolder
  - type: PlantGrowth
    waterConsumption: 0
    nutrientConsumption: 0
- type: entity
  id: selector-environment-temperature-test
  components:
  - type: Plant
    lifespan: 100
    maturation: 10
    production: 3
  - type: PlantHolder
  - type: PlantAtmospheric
    lowHeatTolerance: 283
    highHeatTolerance: 303
    lowPressureTolerance: 81
    highPressureTolerance: 121
    heatToleranceDamage: 2
    pressureToleranceDamage: 2
- type: entity
  id: selector-environment-high-endurance-test
  parent: selector-environment-temperature-test
  components:
  - type: Plant
    endurance: 200
";

    [Test]
    public async Task NativePositiveRecoveryRollDoublesButStarvationAndDirectHealthDoNot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var sawHealing = false;
            for (var i = 0; i < 16; i++)
            {
                var tray = e.SpawnEntity("selector-environment-test-tray", map.GridCoords);
                var plant = e.SpawnEntity("selector-environment-growth-test", map.GridCoords);
                var holder = e.GetComponent<PlantHolderComponent>(plant);
                var genes = e.GetComponent<PlantComponent>(plant);
                var growth = e.GetComponent<PlantGrowthComponent>(plant);
                var native = PlantOperationalStats.Native(genes, growth);
                var selected = native with { RecoveryMultiplier = 2, AppliedSelectorState = true };
                float Run(PlantOperationalStats stats)
                {
                    holder.Health = 50;
                    holder.Age = 1;
                    holder.SkipAging = 0;
                    var ev = new PlantGrowEvent(tray, stats);
                    e.EventBus.RaiseLocalEvent(plant, ref ev);
                    return holder.Health - 50;
                }

                // Repeated same entity/tick uses the identical native random roll.
                // No other damage/healing systems exist on this fixture plant.
                var ordinary = Run(native);
                Assert.That(ordinary, Is.GreaterThanOrEqualTo(0));
                sawHealing |= ordinary > 0;
                Assert.That(Run(selected), Is.EqualTo(2 * ordinary));
                holder.Health = 50;
                e.System<PlantHolderSystem>().AdjustsHealth(plant, 2);
                Assert.That(holder.Health, Is.EqualTo(52), "Direct healing is not a natural tick recovery.");

                trays.AdjustWater(tray, -100);
                trays.AdjustNutrient(tray, -100);
                var hungry = Run(native);
                Assert.That(hungry, Is.LessThan(0));
                Assert.That(Run(selected), Is.EqualTo(hungry), "Starvation damage is never multiplied.");
            }

            Assert.That(sawHealing, Is.True, "Fixture must exercise an actually successful 35% native recovery roll.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NativeTemperatureCheckExpandsOnlyHeatThresholdAndKeepsPressureDamage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var atmosphere = e.System<AtmosphereSystem>();
            var transform = e.System<SharedTransformSystem>();
            var tray = e.SpawnEntity("selector-environment-test-tray", map.GridCoords);
            var plant = e.SpawnEntity("selector-environment-temperature-test", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var genes = e.GetComponent<PlantComponent>(plant);
            var airGenes = e.GetComponent<PlantAtmosphericComponent>(plant);
            var native = PlantOperationalStats.Native(genes, atmosphere: airGenes);
            var selected = native with { TemperatureRangeBonusK = 15, AppliedSelectorState = true };
            atmosphere.SetSafeGridAtmosphere(map.Grid.Owner);
            atmosphere.SetInitialTileAtmosphere(map.Grid.Owner, [transform.GetGridTilePositionOrDefault(plant)],
                new GasMixture(Atmospherics.CellVolume));
            var mixture = atmosphere.GetContainingMixture(plant, true)!;
            void Run(float temperature, PlantOperationalStats stats)
            {
                mixture.Clear();
                mixture.Temperature = temperature;
                mixture.SetMoles(Gas.Nitrogen, 125 * mixture.Volume / (Atmospherics.R * temperature));
                holder.Health = 100;
                var ev = new PlantGrowEvent(tray, stats, ScheduledCycle: true);
                e.EventBus.RaiseLocalEvent(plant, ref ev);
            }

            Run(304, native);
            Assert.That(holder.ImproperHeat, Is.True);
            Assert.That(holder.ImproperPressure, Is.True);
            Assert.That(holder.Health, Is.EqualTo(96));
            var pressureViolation = holder.LastPressureViolation;

            Run(304, selected);
            Assert.That(holder.ImproperHeat, Is.False);
            Assert.That(holder.LastHeatViolation, Is.Null);
            Assert.That(holder.ImproperPressure, Is.True);
            Assert.That(holder.LastPressureViolation!.Value.Limit, Is.EqualTo(pressureViolation!.Value.Limit));
            Assert.That(holder.Health, Is.EqualTo(98));

            Run(311, selected);
            Assert.That(holder.ImproperHeat, Is.True);
            Assert.That(holder.Health, Is.EqualTo(96));
            Assert.That(airGenes.LowHeatTolerance, Is.EqualTo(283));
            Assert.That(airGenes.HighHeatTolerance, Is.EqualTo(303));
            Assert.That(airGenes.LowPressureTolerance, Is.EqualTo(81));
            Assert.That(airGenes.HighPressureTolerance, Is.EqualTo(121));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SevereAtmosphereUsesOneCapAndEnduranceStillMatters()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var atmosphere = e.System<AtmosphereSystem>();
            var transform = e.System<SharedTransformSystem>();
            var tray = e.SpawnEntity("selector-environment-test-tray", map.GridCoords);
            var normal = e.SpawnEntity("selector-environment-temperature-test", map.GridCoords);
            var hardy = e.SpawnEntity("selector-environment-high-endurance-test", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(normal);
            var high = e.GetComponent<PlantHolderComponent>(hardy);
            high.Health = e.GetComponent<PlantComponent>(hardy).Endurance;
            Assert.That(high.Health, Is.EqualTo(200));

            atmosphere.SetSafeGridAtmosphere(map.Grid.Owner);
            atmosphere.SetInitialTileAtmosphere(map.Grid.Owner, [transform.GetGridTilePositionOrDefault(normal)],
                new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.TCMB });
            var mixture = atmosphere.GetContainingMixture(normal, true)!;
            Assert.That(mixture.TotalMoles, Is.Zero);

            void Tick(EntityUid plant, bool scheduled = true)
            {
                var ev = new PlantGrowEvent(tray, ScheduledCycle: scheduled);
                e.EventBus.RaiseLocalEvent(plant, ref ev);
            }

            Tick(normal);
            Tick(hardy);
            Assert.That(holder.Health, Is.EqualTo(93f));
            Assert.That(high.Health, Is.EqualTo(193f), "A high-Endurance gene still gives a larger health budget.");
            Assert.That(holder.ImproperHeat && holder.ImproperPressure, Is.True);

            // A forced care cycle is charged the old penalty, not 15 seconds of exposure.
            Tick(hardy, false);
            Assert.That(high.Health, Is.EqualTo(189f));

            // High pressure alone is capped even at 500 kPa.
            mixture.Temperature = 293f;
            mixture.SetMoles(Gas.Nitrogen, 500f * mixture.Volume / (Atmospherics.R * mixture.Temperature));
            Tick(normal);
            Assert.That(holder.Health, Is.EqualTo(86.5f));
            Assert.That(holder.ImproperHeat, Is.False);
            Assert.That(holder.ImproperPressure, Is.True);

            mixture.Clear();
            mixture.Temperature = Atmospherics.TCMB;
            e.System<PlantHolderSystem>().AdjustsHealth(normal, 6.5f - holder.Health);
            Tick(normal);
            Assert.That(holder.Dead, Is.True);
            Assert.That(holder.Health, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
