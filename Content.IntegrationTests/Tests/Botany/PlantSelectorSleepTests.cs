using System.Threading.Tasks;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorSleepTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: selector-sleep-test-tray
  components:
  - type: PlantTray
- type: entity
  id: selector-sleep-test-plant
  components:
  - type: Plant
    yield: 3
    lifespan: 100
    maturation: 10
    production: 3
    oldAgeDamage: 4
  - type: PlantHolder
  - type: PlantHarvest
    harvestRepeat: Repeat
  - type: PlantGrowth
    waterConsumption: 2
    nutrientConsumption: 0
  - type: PlantToxins
    toxinsTolerance: 4
    toxinUptakeDivisor: 10
- type: entity
  id: selector-sleep-atmosphere-test-plant
  components:
  - type: Plant
    lifespan: 100
  - type: PlantHolder
  - type: PlantAtmospheric
    lowHeatTolerance: 100000
    highHeatTolerance: 200000
    lowPressureTolerance: 100000
    highPressureTolerance: 200000
";

    [Test]
    public async Task DormancyBlocksAmbientDamageInGrowthEvent()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("selector-sleep-test-tray", map.GridCoords);
            var normalPlant = e.SpawnEntity("selector-sleep-atmosphere-test-plant", map.GridCoords);
            var selectedPlant = e.SpawnEntity("selector-sleep-atmosphere-test-plant", map.GridCoords);
            var normalHolder = e.GetComponent<PlantHolderComponent>(normalPlant);
            var selectedHolder = e.GetComponent<PlantHolderComponent>(selectedPlant);
            normalHolder.Health = selectedHolder.Health = 50;
            var stats = PlantOperationalStats.Native(e.GetComponent<PlantComponent>(normalPlant));
            var normal = new PlantGrowEvent(tray, stats, ScheduledCycle: true);
            e.EventBus.RaiseLocalEvent(normalPlant, ref normal);
            var selected = new PlantGrowEvent(tray, stats with
            { AppliedSelectorState = true, SleepWithoutWater = true }, ScheduledCycle: true);
            e.EventBus.RaiseLocalEvent(selectedPlant, ref selected);
            Assert.That(normalHolder.Health, Is.EqualTo(43));
            Assert.That(selectedHolder.Health, Is.EqualTo(50));
            Assert.That(selectedHolder.ImproperHeat, Is.True);
            Assert.That(selectedHolder.ImproperPressure, Is.True);
            Assert.That(selectedHolder.LastHeatViolation, Is.Not.Null);
            Assert.That(selectedHolder.LastPressureViolation, Is.Not.Null);
        });
        await pair.CleanReturnAsync();
    }
    private record struct Tick(int Age, int Skip, float Health, float Water, bool Ready, float Toxins);

    [Test]
    public async Task DormancyPausesResourceStarvationAndRestartsMaturationAtRetainedAge()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var sawNativeAdvance = false;
            var sawThresholdCrossing = false;
            for (var i = 0; i < 32; i++)
            {
                var tray = e.SpawnEntity("selector-sleep-test-tray", map.GridCoords);
                var plant = e.SpawnEntity("selector-sleep-test-plant", map.GridCoords);
                var trayData = e.GetComponent<PlantTrayComponent>(tray);
                var holder = e.GetComponent<PlantHolderComponent>(plant);
                var genes = e.GetComponent<PlantComponent>(plant);
                var growth = e.GetComponent<PlantGrowthComponent>(plant);
                var toxinGenes = e.GetComponent<PlantToxinsComponent>(plant);
                var harvest = e.GetComponent<PlantHarvestComponent>(plant);
                var native = PlantOperationalStats.Native(genes, growth, toxinGenes, harvest);
                var selected = native with { AppliedSelectorState = true, SleepWithoutWater = true };
                Tick Run(PlantOperationalStats stats, float water, float food, float toxins = 0,
                    int age = 1, bool ready = false, int skip = 0)
                {
                    trays.AdjustWater(tray, water - trayData.WaterLevel);
                    trays.AdjustNutrient(tray, food - trayData.NutritionLevel);
                    trays.AdjustToxin(tray, toxins - trayData.ToxinLevel);
                    holder.Age = age;
                    holder.SkipAging = skip;
                    holder.Health = 50;
                    holder.LastHarvest = age;
                    holder.ReadyForHarvest = ready;
                    var ev = new PlantGrowEvent(tray, stats);
                    e.EventBus.RaiseLocalEvent(plant, ref ev);
                    return new(holder.Age, holder.SkipAging, holder.Health, trayData.WaterLevel,
                        holder.ReadyForHarvest, trayData.ToxinLevel);
                }

                // Same entity/tick -> same native seeded draws. Wet behavior is identical.
                Assert.That(Run(selected, 30, 100), Is.EqualTo(Run(native, 30, 100)));
                var normalDry = Run(native, 0, 100);
                var sleeping = Run(selected, 0, 100);
                sawNativeAdvance |= normalDry.Age > 1;
                Assert.That(normalDry.Skip, Is.EqualTo(1));
                Assert.That(sleeping.Age, Is.EqualTo(1));
                Assert.That(sleeping.Skip, Is.Zero);
                Assert.That(sleeping.Health, Is.EqualTo(50));
                Assert.That(sleeping.Health, Is.GreaterThanOrEqualTo(50));
                Assert.That(Run(selected with { WaterConsumption = 0 }, 10, 100).Age, Is.EqualTo(1));

                // Without water consumption and just above threshold, sleep is inactive.
                Assert.That(Run(selected with { WaterConsumption = 0 }, 10.1f, 100),
                    Is.EqualTo(Run(native with { WaterConsumption = 0 }, 10.1f, 100)));

                var crossingNative = Run(native, 11, 100);
                var crossingSelected = Run(selected, 11, 100);
                Assert.That(crossingSelected.Water, Is.EqualTo(crossingNative.Water));
                if (crossingNative.Water <= 10)
                {
                    sawThresholdCrossing |= crossingNative.Age > 1;
                    Assert.That(crossingSelected.Age, Is.EqualTo(1));
                    Assert.That(crossingSelected.Skip, Is.Zero);
                    Assert.That(crossingSelected.Health, Is.EqualTo(50));
                }
                else
                    Assert.That(crossingSelected, Is.EqualTo(crossingNative));

                // Either resource independently triggers dormancy.
                var hungry = Run(selected, 0, 0);
                Assert.That(hungry.Health, Is.EqualTo(50));
                Assert.That(Run(selected, 30, 5).Age, Is.EqualTo(1));
                Assert.That(hungry.Skip, Is.Zero);
                Assert.That(Run(native, 0, 0).Skip, Is.EqualTo(2));
                Assert.That(Run(selected, 0, 100, skip: 2).Skip, Is.EqualTo(1));

                // Toxic and already-old plants still suffer their independent native damage.
                var poisoned = Run(selected, 0, 0, toxins: 10);
                Assert.That(poisoned.Health, Is.EqualTo(hungry.Health - 1));
                Assert.That(poisoned.Toxins, Is.EqualTo(9));
                var old = Run(selected, 0, 0, age: 101);
                Assert.That(old.Health, Is.EqualTo(hungry.Health - 4));

                // The existing ready crop is not invalidated by the dry tick.
                var ready = Run(selected, 0, 100, age: 20, ready: true);
                Assert.That(ready.Ready, Is.True);
                Assert.That(ready.Age, Is.EqualTo(20));
                var awake = Run(selected, 30, 100, age: 20, ready: true);
                var clock = e.GetComponent<PlantDormancyComponent>(plant);
                Assert.That(clock.Sleeping, Is.False);
                Assert.That(clock.WakeAge, Is.EqualTo(20));
                Assert.That(awake.Age, Is.GreaterThanOrEqualTo(20));
                Assert.That(clock.GrowthAge(awake.Age), Is.LessThan(genes.Maturation));
                Assert.That(awake.Ready, Is.True);
                var progress = e.EnsureComponent<PlantSelectorStateComponent>(plant);
                progress.RoundSeed = "test-round";
                progress.SpeciesId = "selector-sleep-test-plant";
                progress.OwnedNodes.Add("unique-sleep");
                var snapshot = e.SpawnEntity(null, map.GridCoords);
                var copies = e.System<BotanySnapshotSystem>();
                copies.CloneComponents(plant, snapshot, lifecycle: false, inheritSelectorState: true);
                Assert.That(e.GetComponent<PlantSelectorStateComponent>(snapshot).OwnedNodes.Contains("unique-sleep"), Is.True);
                Assert.That(e.HasComponent<PlantDormancyComponent>(snapshot), Is.False);
                var ordinaryCopy = e.SpawnEntity(null, map.GridCoords);
                copies.CloneComponents(plant, ordinaryCopy, lifecycle: false, inheritSelectorState: false);
                Assert.That(e.HasComponent<PlantSelectorStateComponent>(ordinaryCopy), Is.False);
                Assert.That(e.HasComponent<PlantDormancyComponent>(ordinaryCopy), Is.False);
                // The next immature tick cannot create a replacement crop early.
                Assert.That(Run(selected, 30, 100, age: 21).Ready, Is.False);
                Assert.That(genes.Production, Is.EqualTo(3));
                Assert.That(growth.WaterConsumption, Is.EqualTo(2));
            }
            Assert.That(sawNativeAdvance, Is.True, "Fixture must exercise an actually successful 80% native age draw.");
            Assert.That(sawThresholdCrossing, Is.True, "Fixture must exercise simultaneous age and threshold-crossing resource draws.");
        });
        await pair.CleanReturnAsync();
    }
}
