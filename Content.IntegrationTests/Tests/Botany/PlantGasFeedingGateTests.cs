#nullable enable annotations

using System;
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.Random.Helpers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantGasFeedingGateTests
{
    [TestPrototypes]
    private const string GasProducer = @"
- type: entity
  id: GasFeedingTestTomato
  parent: TomatoPlants
  components:
  - type: Plant
    potency: 100
  - type: PlantConsumeExudeGas
    exudeGasses:
      Nitrium: 0.0125
    consumeGasses:
      Oxygen: 0.5
      Nitrogen: 0.25
";

    private static (EntityUid Tray, EntityUid Plant, GasMixture Air) Setup(IEntityManager e, EntityUid grid,
        EntityCoordinates coords, bool planted = true, Func<EntityUid, bool>? select = null)
    {
        var atmosphere = e.System<AtmosphereSystem>();
        atmosphere.SetSafeGridAtmosphere(grid);
        var tray = e.SpawnAttachedTo("hydroponicsTray", coords);
        var tile = e.System<SharedTransformSystem>().GetGridTilePositionOrDefault(tray);
        var air = new GasMixture(Atmospherics.CellVolume) { Temperature = 293.15f };
        air.SetMoles(Gas.Oxygen, 25f);
        air.SetMoles(Gas.Nitrogen, 75f);
        atmosphere.SetInitialTileAtmosphere(grid, [tile], air);
        var plant = e.SpawnAttachedTo("GasFeedingTestTomato", coords);
        if (select != null)
        {
            // The native predicted random source is seeded by tick+NetEntity.
            // Choose a real entity which will perform the water/feed draw this tick.
            for (var i = 0; i < 32 && !select(plant); i++)
            {
                e.DeleteEntity(plant);
                plant = e.SpawnAttachedTo("GasFeedingTestTomato", coords);
            }
            Assert.That(select(plant), Is.True, "No entity with the deterministic consumption draw.");
        }
        if (planted)
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
        return (tray, plant, atmosphere.GetContainingMixture(plant, true, true)!);
    }

    private static void Cycle(IEntityManager e, IGameTiming timing, EntityUid plant)
    {
        var holder = e.GetComponent<PlantHolderComponent>(plant);
        holder.LastCycle = timing.CurTime - holder.CycleDelay;
        e.System<PlantSystem>().UpdatePlant(plant);
    }

    private static void ResetAir(GasMixture air)
    {
        air.SetMoles(Gas.Oxygen, 25f);
        air.SetMoles(Gas.Nitrogen, 75f);
        air.SetMoles(Gas.Nitrium, 0f);
    }

    private static void CheckFedExchange(GasMixture air, bool emitted)
    {
        Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(24.5f).Within(.0001f));
        Assert.That(air.GetMoles(Gas.Nitrogen), Is.EqualTo(74.75f).Within(.0001f));
        Assert.That(air.GetMoles(Gas.Nitrium), Is.EqualTo(emitted ? 1.25f : 0f).Within(.0001f));
    }

    [Test]
    public async Task MissingOneRequiredGasStillConsumesTheOtherHurtsAndPausesUntilReplenished()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (_, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            // Suppress natural healing, not gas uptake, for an exact health assertion.
            e.System<PlantHolderSystem>().AdjustsSkipAging(plant, 100);
            air.SetMoles(Gas.Oxygen, .25f); // insufficient; no partial debit of this gas
            air.SetMoles(Gas.Nitrogen, 99.75f);
            var health = holder.Health;
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(holder.MissingGas, Is.True);
            Assert.That(holder.Health, Is.EqualTo(health - 1f));
            Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(.25f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrogen), Is.EqualTo(99.5f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrium), Is.Zero);

            // Two unmet requirements still cost two HP, without counting as production.
            // Keep normal pressure with an unrelated gas so atmospheric damage is absent.
            air.SetMoles(Gas.Oxygen, 0f);
            air.SetMoles(Gas.Nitrogen, 0f);
            air.SetMoles(Gas.CarbonDioxide, 100f);
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(holder.MissingGas, Is.True);
            Assert.That(holder.Health, Is.EqualTo(health - 3f));
            Assert.That(air.GetMoles(Gas.Nitrium), Is.Zero);

            // Exactly the required oxygen amount suffices. The next scheduled
            // cycle pays exactly one output, not the missed cycles.
            air.SetMoles(Gas.CarbonDioxide, 0f);
            air.SetMoles(Gas.Oxygen, .5f);
            air.SetMoles(Gas.Nitrogen, 99.5f);
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(holder.MissingGas, Is.False);
            Assert.That(holder.Health, Is.EqualTo(health - 3f));
            Assert.That(air.GetMoles(Gas.Oxygen), Is.Zero);
            Assert.That(air.GetMoles(Gas.Nitrogen), Is.EqualTo(99.25f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrium), Is.EqualTo(1.25f).Within(.0001f));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("water")]
    [TestCase("nutrition")]
    public async Task NativeFeedingThresholdPausesOnlyEmissionAndRefillingResumes(string resource)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (tray, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords);
            var trays = e.System<PlantTraySystem>();
            var soil = e.GetComponent<PlantTrayComponent>(tray);
            if (resource == "water") trays.AdjustWater(tray, 10f - soil.WaterLevel);
            else trays.AdjustNutrient(tray, 5f - soil.NutritionLevel);
            Cycle(e, pair.Server.Timing, plant);
            CheckFedExchange(air, false);
            Assert.That(e.GetComponent<PlantHolderComponent>(plant).MissingGas, Is.False);
            Assert.That(resource == "water" ? soil.WaterLevel : soil.NutritionLevel,
                Is.LessThanOrEqualTo(resource == "water" ? 10f : 5f));

            trays.AdjustWater(tray, 100f);
            trays.AdjustNutrient(tray, 100f);
            ResetAir(air);
            Cycle(e, pair.Server.Timing, plant);
            CheckFedExchange(air, true);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("water")]
    [TestCase("nutrition")]
    public async Task CrossingThresholdDuringNativeConsumptionBlocksThatSameTick(string resource)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (tray, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords, select: uid =>
                SharedRandomExtensions.PredictedRandom(pair.Server.Timing, e.GetNetEntity(uid)).NextDouble() < .75);
            var trays = e.System<PlantTraySystem>();
            var growth = e.System<PlantGrowthSystem>();
            var soil = e.GetComponent<PlantTrayComponent>(tray);
            // With age skipping, the first deterministic draw belongs to the only
            // nonzero resource consumption. The initial reservoir is still sufficient.
            e.System<PlantHolderSystem>().AdjustsSkipAging(plant, 100);
            var threshold = resource == "water" ? 10f : 5f;
            if (resource == "water")
            {
                growth.AdjustNutrientConsumption(plant, -100f);
                trays.AdjustWater(tray, threshold + .1f - soil.WaterLevel);
            }
            else
            {
                growth.AdjustWaterConsumption(plant, -100f);
                trays.AdjustNutrient(tray, threshold + .1f - soil.NutritionLevel);
            }
            Assert.That(resource == "water" ? soil.WaterLevel : soil.NutritionLevel, Is.GreaterThan(threshold));
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(resource == "water" ? soil.WaterLevel : soil.NutritionLevel, Is.LessThanOrEqualTo(threshold));
            CheckFedExchange(air, false);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZeroEffectiveConsumptionStillNeedsNativeFeedingThresholdsAndDoesNotDeplete()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (tray, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords);
            var soil = e.GetComponent<PlantTrayComponent>(tray);
            var trays = e.System<PlantTraySystem>();
            var genes = e.GetComponent<PlantComponent>(plant);
            var native = PlantOperationalStats.Native(genes, e.GetComponent<PlantGrowthComponent>(plant));
            var projected = native with { AppliedSelectorState = true, WaterConsumption = 0f, NutrientConsumption = 0f };
            void ProjectedCycle()
            {
                var grow = new PlantGrowEvent(tray, projected, ScheduledCycle: true);
                e.EventBus.RaiseLocalEvent(plant, ref grow);
            }

            trays.AdjustWater(tray, 10.25f - soil.WaterLevel);
            trays.AdjustNutrient(tray, 5.25f - soil.NutritionLevel);
            ProjectedCycle();
            CheckFedExchange(air, true);
            Assert.That(soil.WaterLevel, Is.EqualTo(10.25f).Within(.0001f));
            Assert.That(soil.NutritionLevel, Is.EqualTo(5.25f).Within(.0001f));

            ResetAir(air);
            trays.AdjustWater(tray, -.25f);
            ProjectedCycle();
            CheckFedExchange(air, false);
            Assert.That(soil.WaterLevel, Is.EqualTo(10f).Within(.0001f));
            trays.AdjustWater(tray, .25f);
            trays.AdjustNutrient(tray, -.25f);
            ResetAir(air);
            ProjectedCycle();
            CheckFedExchange(air, false);
            Assert.That(soil.NutritionLevel, Is.EqualTo(5f).Within(.0001f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FatalMissingGasDeficitCannotEmitAndSubsequentCyclesCannotExchange()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (_, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var health = e.System<PlantHolderSystem>();
            health.AdjustsSkipAging(plant, 100);
            health.AdjustsHealth(plant, 1f - holder.Health);
            air.SetMoles(Gas.Oxygen, 0f);
            air.SetMoles(Gas.Nitrogen, 100f);
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(holder.Dead, Is.True);
            Assert.That(holder.Health, Is.Zero);
            Assert.That(holder.MissingGas, Is.True);
            Assert.That(air.GetMoles(Gas.Nitrogen), Is.EqualTo(99.75f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrium), Is.Zero);
            ResetAir(air);
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(25f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrogen), Is.EqualTo(75f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrium), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FedImmaturePlantsAndOrdinaryThermalStressStillEmitButForcedCareDoesNot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (_, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            Assert.That(holder.Age, Is.LessThan(e.GetComponent<PlantComponent>(plant).Maturation));
            e.System<PlantSystem>().ForceUpdate(plant);
            Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(25f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrogen), Is.EqualTo(75f).Within(.0001f));
            Assert.That(air.GetMoles(Gas.Nitrium), Is.Zero);
            Cycle(e, pair.Server.Timing, plant);
            CheckFedExchange(air, true);

            ResetAir(air);
            air.Temperature = 340f;
            Cycle(e, pair.Server.Timing, plant);
            Assert.That(holder.ImproperHeat, Is.True);
            Assert.That(holder.Dead, Is.False);
            CheckFedExchange(air, true);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task NoSoilGrowthComponentIsExemptButUnplantedOrdinaryPlantIsNot(bool gasOnly)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (tray, plant, air) = Setup(e, map.Grid.Owner, map.GridCoords, planted: gasOnly);
            if (gasOnly)
                e.RemoveComponent<PlantGrowthComponent>(plant);
            else
                Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.Null);
            var trays = e.System<PlantTraySystem>();
            trays.AdjustWater(tray, -100f);
            trays.AdjustNutrient(tray, -100f);
            Cycle(e, pair.Server.Timing, plant);
            CheckFedExchange(air, gasOnly);
        });
        await pair.CleanReturnAsync();
    }
}
