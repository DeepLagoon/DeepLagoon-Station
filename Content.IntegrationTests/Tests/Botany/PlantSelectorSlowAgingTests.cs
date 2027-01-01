using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorSlowAgingTests
{
    private static (GenomeMap Map, GenomeNode Node, EntProtoId Mutation) FindCrop(IEntityManager e,
        IPrototypeManager prototypes)
    {
        var maps = e.System<PlantSelectorMapSystem>();
        var botany = e.System<BotanySystem>();
        foreach (var proto in prototypes.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract ||
                !botany.TryGetPlantComponent<PlantComponent>(null, proto.ID, out var genes) ||
                genes.Lifespan != MathF.Truncate(genes.Lifespan) ||
                genes.Endurance != MathF.Truncate(genes.Endurance) || genes.OldAgeDamage <= 0 ||
                !botany.TryGetPlantComponent<PlantHolderComponent>(null, proto.ID, out _) ||
                !botany.TryGetPlantComponent<PlantDataComponent>(null, proto.ID, out var data) ||
                data.MutationPrototypes.Count == 0 ||
                !botany.TryGetPlantComponent<PlantHarvestComponent>(null, proto.ID, out var harvest) ||
                harvest.HarvestRepeat == HarvestType.SelfHarvest ||
                !botany.TryGetPlantComponent<PlantGrowthComponent>(null, proto.ID, out _) ||
                !maps.TryGetMap(proto.ID, out var map))
                continue;
            if (map.Nodes.FirstOrDefault(n => n.PropertyId == "slowaging") is { } node)
                return (map, node, data.MutationPrototypes[0]);
        }
        throw new InvalidOperationException("No slowaging node on a repeatable, mutable species in this generated round.");
    }

    private static EntityUid SpawnCrop(IEntityManager e, EntityCoordinates coordinates, GenomeMap map, GenomeNode node,
        out EntityUid tray)
    {
        tray = e.SpawnEntity("hydroponicsTray", coordinates);
        var plant = e.SpawnEntity(map.SpeciesId, coordinates);
        e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
        var genes = e.GetComponent<PlantComponent>(plant);
        var plants = e.System<PlantSystem>();
        plants.AdjustYield(plant, 2 - genes.Yield);
        plants.AdjustMaturation(plant, 1 - genes.Maturation);
        plants.AdjustProduction(plant, 3 - genes.Production);
        plants.AdjustLifespan(plant, (int) (1000 - genes.Lifespan));
        plants.AdjustEndurance(plant, (int) (100 - genes.Endurance));
        Assert.That(genes.Endurance, Is.EqualTo(100));
        e.GetComponent<PlantDataComponent>(plant).ProductPrototypes = ["FoodTomato"];
        if (e.GetComponent<PlantHarvestComponent>(plant).HarvestRepeat == HarvestType.NoRepeat)
            e.System<PlantHarvestSystem>().ChangeHarvestRepeat(plant);
        var holder = e.GetComponent<PlantHolderComponent>(plant);
        holder.Age = 20;
        holder.Health = genes.Endurance;
        holder.YieldMod = 1;
        var state = e.EnsureComponent<PlantSelectorStateComponent>(plant);
        state.RoundSeed = map.RoundSeed;
        state.SpeciesId = map.SpeciesId;
        state.OwnedNodes.Add(node.Id);
        return plant;
    }

    [Test]
    public async Task OnlyCompletedHarvestEarnsProspectiveWearAndNeverChangesCadence()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var (map, node, mutation) = FindCrop(e, pair.Server.ResolveDependency<IPrototypeManager>());
            var plant = SpawnCrop(e, coordinates.GridCoords, map, node, out var tray);
            var genes = e.GetComponent<PlantComponent>(plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var holders = e.System<PlantHolderSystem>();
            var plants = e.System<PlantSystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var history = e.System<HarvestLimitSystem>();
            var user = e.SpawnEntity(null, coordinates.GridCoords);
            var state = e.GetComponent<PlantSelectorStateComponent>(plant);
            var selected = plants.GetOperationalStats(plant);
            Assert.That(selected.Production, Is.GreaterThan(genes.Production), "Independent +30% interval penalty.");
            holders.AdjustsAge(plant, 2);
            Assert.That(holders.GetWearAge(plant), Is.EqualTo(22));
            holder.ReadyForHarvest = true;
            try
            {
                config.SetCVar(HarvestCVars.GridLimit, 1);
                harvest.DoHarvest(plant, user);
                Assert.That(e.HasComponent<PendingHarvestComponent>(plant), Is.True);
                Assert.That(history.ReadCompletedHarvests(plant), Is.Zero);
                holders.AdjustsAge(plant, 2);
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(24));
                e.DeleteEntity(e.EntityQuery<GrownHarvestProductComponent>().Single().Owner);
                harvest.DoHarvest(plant, user);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(24), "No retroactive discount.");

                holders.AdjustsAge(plant, 1);
                Assert.That(holder.Age, Is.EqualTo(25));
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(24.5));
                holders.AdjustsAge(plant, 7);
                Assert.That(holder.Age, Is.EqualTo(32));
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(28));
                Assert.That(selected.ProductionElapsed(holder.Age, holder.LastHarvest), Is.True);

                // At a threshold equal to wear age, no old-age warning; chronological age is already beyond it.
                plants.AdjustLifespan(plant, (int) (28 - genes.Lifespan));
                holder.Health = genes.Endurance / 2;
                Assert.That(plants.GetPlantHealthWarnings(plant).Any(w =>
                    w.HealthState == "plant-component-plant-old-adjective"), Is.False);
                var stats = plants.GetOperationalStats(plant);
                // Remove unrelated gas/atmos damage for this exact old-age observation.
                if (e.HasComponent<PlantAtmosphericComponent>(plant))
                    e.RemoveComponent<PlantAtmosphericComponent>(plant);
                if (e.HasComponent<PlantConsumeExudeGasComponent>(plant))
                    e.RemoveComponent<PlantConsumeExudeGasComponent>(plant);
                // Keep exactly the same non-age damage state on two same-tick growth events.
                // With no tray reference, native resource/age RNG is untouched by this observation.
                // Other fixed trait damage, if present, is identical between these events.
                float GrowAt(float threshold)
                {
                    holder.Health = genes.Endurance;
                    holder.ReadyForHarvest = false;
                    holder.LastHarvest = holder.Age;
                    var ev = new PlantGrowEvent(EntityUid.Invalid, stats with { Lifespan = threshold });
                    e.EventBus.RaiseLocalEvent(plant, ref ev);
                    return holder.Health;
                }
                var notOld = GrowAt(28);
                var old = GrowAt(27);
                Assert.That(notOld - old, Is.EqualTo(genes.OldAgeDamage).Within(0.001f));
                holders.AdjustsAge(plant, 1);
                holder.Health = genes.Endurance / 2;
                Assert.That(plants.GetPlantHealthWarnings(plant).Any(w =>
                    w.HealthState == "plant-component-plant-old-adjective"), Is.True);
                Assert.That(plants.GetOperationalStats(plant).Production, Is.EqualTo(selected.Production));
                var snapshot = e.System<BotanySystem>().ClonePlantSnapshotData(plant, cloneLifecycle: true)!.Value;
                Assert.That(e.HasComponent<PlantSelectorAgingComponent>(snapshot), Is.False);
                Assert.That(e.HasComponent<PlantHarvestHistoryComponent>(snapshot), Is.False);
                var packet = e.System<BotanySystem>().SpawnSeedPacket(e.GetComponent<PlantDataComponent>(plant),
                    map.SpeciesId, plant, coordinates.GridCoords, user);
                var seedData = e.GetComponent<SeedComponent>(packet).PlantData!.Value;
                Assert.That(e.HasComponent<PlantSelectorAgingComponent>(seedData), Is.False);

                state.OwnedNodes.Add("not-on-this-map");
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(holder.Age), "A stale node voids the clock.");
                state.OwnedNodes.Remove("not-on-this-map");
                holders.AdjustsAge(plant, 2);
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(holder.Age - 1), "No old saved discount reappears.");

                e.System<PlantMutationSystem>().SpeciesChange(plant, mutation);
                var replacement = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
                Assert.That(replacement, Is.Not.EqualTo(plant));
                Assert.That(history.ReadCompletedHarvests(replacement), Is.Zero);
                Assert.That(e.HasComponent<PlantSelectorAgingComponent>(replacement), Is.False);
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NativeAgeRngSleepSkipAndForceUpdatesEarnOnlyActualAdvances()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var (map, node, _) = FindCrop(e, pair.Server.ResolveDependency<IPrototypeManager>());
            var holders = e.System<PlantHolderSystem>();
            var plants = e.System<PlantSystem>();
            var trays = e.System<PlantTraySystem>();
            EntityUid last = default;
            var advances = 0;
            var skips = 0;
            for (var i = 0; i < 32; i++)
            {
                var plant = SpawnCrop(e, coordinates.GridCoords, map, node, out var tray);
                last = plant;
                // The first test proves the actual batch wiring; isolate the RNG in this fixture.
                e.EnsureComponent<PlantHarvestHistoryComponent>(plant).RecordCompleted();
                var holder = e.GetComponent<PlantHolderComponent>(plant);
                var stats = plants.GetOperationalStats(plant) with { WaterConsumption = 0, NutrientConsumption = 0 };
                trays.AdjustWater(tray, 100);
                trays.AdjustNutrient(tray, 100);
                var age = holder.Age;
                var growth = new PlantGrowEvent(tray, stats, ScheduledCycle: true);
                e.EventBus.RaiseLocalEvent(plant, ref growth);
                var delta = holder.Age - age;
                Assert.That(delta, Is.InRange(0, 1));
                advances += delta;
                skips += 1 - delta;
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(age + delta * 0.5));

                age = holder.Age;
                var wear = holders.GetWearAge(plant);
                holder.SkipAging = 1;
                e.EventBus.RaiseLocalEvent(plant, ref growth);
                Assert.That(holder.Age, Is.EqualTo(age));
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(wear));
                holder.SkipAging = 0;
                plants.ForceUpdate(plant);
                Assert.That(holder.Age, Is.EqualTo(age));
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(wear));

                trays.AdjustWater(tray, -1000);
                holder.SkipAging = 0;
                var sleeping = new PlantGrowEvent(tray, stats with { SleepWithoutWater = true }, ScheduledCycle: true);
                e.EventBus.RaiseLocalEvent(plant, ref sleeping);
                Assert.That(holder.Age, Is.EqualTo(age));
                Assert.That(holders.GetWearAge(plant), Is.EqualTo(wear));
                if (advances > 0 && skips > 0)
                    break;
            }
            Assert.That(advances, Is.Positive);
            Assert.That(skips, Is.Positive);

            // Round restart invalidates all discounts and excludes the old completed count,
            // even if an administrator exceptionally retains this test specimen.
            holders.AdjustsAge(last, 2);
            e.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
            var retained = e.GetComponent<PlantHolderComponent>(last);
            Assert.That(holders.GetWearAge(last), Is.EqualTo(retained.Age));
            var mapSystem = e.System<PlantSelectorMapSystem>();
            Assert.That(mapSystem.TryGetMap(map.SpeciesId, out var nextMap), Is.True);
            if (nextMap!.Nodes.FirstOrDefault(n => n.PropertyId == "slowaging") is { } nextNode)
            {
                var state = e.GetComponent<PlantSelectorStateComponent>(last);
                state.RoundSeed = nextMap.RoundSeed;
                state.OwnedNodes = ["root", nextNode.Id];
                holders.AdjustsAge(last, 1);
                Assert.That(holders.GetWearAge(last), Is.EqualTo(retained.Age));
                e.GetComponent<PlantHarvestHistoryComponent>(last).RecordCompleted();
                holders.AdjustsAge(last, 1);
                Assert.That(holders.GetWearAge(last), Is.EqualTo(retained.Age - 0.5));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public void ClockHandlesSkippedAndResetAgeWithoutInventingWear()
    {
        Assert.That(SelectorAgingRules.EarnHalfTicks(2, 20, 20), Is.EqualTo(2));
        Assert.That(SelectorAgingRules.EarnHalfTicks(2, 20, 23), Is.EqualTo(5));
        Assert.That(SelectorAgingRules.EarnHalfTicks(5, 23, 1), Is.Zero);
        Assert.That(SelectorAgingRules.EarnHalfTicks(99, 23, 24), Is.Zero);
        Assert.That(SelectorAgingRules.WearAge(23, 5), Is.EqualTo(20.5));
        Assert.That(SelectorAgingRules.WearAge(23, 99), Is.EqualTo(23));
    }
}
