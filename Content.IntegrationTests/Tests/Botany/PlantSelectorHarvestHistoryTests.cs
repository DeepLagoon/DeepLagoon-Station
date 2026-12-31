using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorHarvestHistoryTests
{
    private static EntityUid Plant(IEntityManager e, EntityCoordinates coordinates, EntProtoId prototype)
    {
        var tray = e.SpawnEntity("hydroponicsTray", coordinates);
        var plant = e.SpawnEntity(prototype, coordinates);
        e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
        var holder = e.GetComponent<PlantHolderComponent>(plant);
        holder.Age = 20;
        holder.ReadyForHarvest = true;
        return plant;
    }

    [Test]
    public async Task OnlyFinishedBatchesCountAndSeedCopiesStartNewHistory()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var history = e.System<HarvestLimitSystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var botany = e.System<BotanySystem>();
            var plant = Plant(e, coordinates.GridCoords, "TomatoPlants");
            var user = e.SpawnEntity("MobHuman", coordinates.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            try
            {
                config.SetCVar(HarvestCVars.GridLimit, 1);
                Assert.That(history.ReadCompletedHarvests(plant), Is.Zero);
                harvest.DoHarvest(plant, user);
                var pending = e.GetComponent<PendingHarvestComponent>(plant);
                Assert.That(pending.PriorHarvests, Is.Zero);
                Assert.That(pending.CountsTowardCurrentPlant, Is.True);
                for (var i = 0; i < 4; i++)
                    harvest.DoHarvest(plant, user);
                Assert.That(history.ReadCompletedHarvests(plant), Is.Zero);
                Assert.That(holder.ReadyForHarvest, Is.True);
                e.DeleteEntity(e.EntityQuery<GrownHarvestProductComponent>().Single().Owner);
                harvest.DoHarvest(plant, user);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                Assert.That(e.HasComponent<PendingHarvestComponent>(plant), Is.False);
                Assert.That(holder.ReadyForHarvest, Is.False);
                harvest.DoHarvest(plant, user);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));

                var packet = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(plant), "TomatoPlants",
                    plant, coordinates.GridCoords, user);
                var seed = e.GetComponent<SeedComponent>(packet);
                Assert.That(history.ReadCompletedHarvests(packet), Is.Null);
                Assert.That(history.ReadCompletedHarvests(seed.PlantData!.Value), Is.Null);
                Assert.That(e.HasComponent<PlantHarvestHistoryComponent>(seed.PlantData.Value), Is.False);
                var lifecycleCopy = botany.ClonePlantSnapshotData(plant, cloneLifecycle: true)!.Value;
                Assert.That(e.HasComponent<PlantHarvestHistoryComponent>(lifecycleCopy), Is.False);
                Assert.That(history.ReadCompletedHarvests(lifecycleCopy), Is.Null);

                var tray = e.SpawnEntity("hydroponicsTray", coordinates.GridCoords);
                var planting = new PlantingSeedAttemptEvent((packet, seed), user);
                e.EventBus.RaiseLocalEvent(tray, ref planting);
                var newPlant = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
                Assert.That(history.ReadCompletedHarvests(newPlant), Is.Zero);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                botany.DeletePlantSnapshot(lifecycleCopy);
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OldSpeciesPendingCropKeepsItsHistoryButDoesNotAgeTheReplacement()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var history = e.System<HarvestLimitSystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var plant = Plant(e, coordinates.GridCoords, "TomatoPlants");
            var tray = e.GetComponent<TransformComponent>(plant).ParentUid;
            var user = e.SpawnEntity(null, coordinates.GridCoords);
            try
            {
                harvest.DoHarvest(plant, user);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                config.SetCVar(HarvestCVars.GridLimit, 0);
                e.GetComponent<PlantHolderComponent>(plant).ReadyForHarvest = true;
                harvest.DoHarvest(plant, user);
                Assert.That(e.GetComponent<PendingHarvestComponent>(plant).PriorHarvests, Is.EqualTo(1));
                e.System<PlantMutationSystem>().SpeciesChange(plant, "BlueTomatoPlants");
                var replacement = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
                var pending = e.GetComponent<PendingHarvestComponent>(replacement);
                Assert.That(pending.PriorHarvests, Is.EqualTo(1));
                Assert.That(pending.CountsTowardCurrentPlant, Is.False);
                Assert.That(pending.PlantPrototype.Id, Is.EqualTo("TomatoPlants"));
                Assert.That(history.ReadCompletedHarvests(replacement), Is.Zero);
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
                harvest.DoHarvest(replacement, user);
                Assert.That(e.HasComponent<PendingHarvestComponent>(replacement), Is.False);
                Assert.That(history.ReadCompletedHarvests(replacement), Is.Zero);
                Assert.That(e.EntityQuery<ProduceComponent>().Count(p => p.PlantProtoId?.Id == "TomatoPlants"), Is.EqualTo(4));
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ActualHistoryNodesUseSavedBatchContextAndLaterNewBatchSeesNewCount()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            var botany = e.System<BotanySystem>();
            var history = e.System<HarvestLimitSystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var species = new[] { "TomatoPlants", "BlueTomatoPlants", "AmbrosiaVulgarisPlants", "AloePlants",
                "PotatoPlants", "ApplePlants", "OrangePlants", "BananaPlants", "CarrotPlants", "CornPlants", "WheatPlants" };
            (EntProtoId Prototype, GenomeMap Map, PurchaseQuote Quote)? chosen = null;
            foreach (var id in species)
            {
                if (!maps.TryGetMap(id, out var map) ||
                    !GameGenomeAdapter.TryRead(botany, e, null, new EntProtoId(id), out var baseline) ||
                    baseline?.Recipe == null || baseline.Stats.HarvestMode != HarvestType.Repeat)
                    continue;
                var allowed = map.Nodes.Where(n => n.Kind != NodeKind.Transition && n.PropertyId != "last")
                    .Select(n => n.Id).ToArray();
                var root = new HashSet<string>(StringComparer.Ordinal) { "root" };
                foreach (var node in map.Nodes.Where(n => n.PropertyId is "long" or "latechem"))
                {
                    var quote = GenomePurchase.QuotePathRequirements(map, root, allowed, node.Id);
                    if (!quote.Accepted)
                        continue;
                    var learned = LearnedGenome.ForMap(map, root.Concat(quote.NewOwned));
                    var first = GameGenomeAdapter.Forecast(baseline, map, learned, 1);
                    var next = GameGenomeAdapter.Forecast(baseline, map, learned, 2);
                    if (first.Projected.Yield < 2 || first.Projected.HarvestMode != HarvestType.Repeat ||
                        first.AllocatedReagents == null || next.AllocatedReagents == null ||
                        first.AllocatedReagents.SequenceEqual(next.AllocatedReagents))
                        continue;
                    chosen = (new EntProtoId(id), map, quote);
                    break;
                }
                if (chosen.HasValue)
                    break;
            }
            Assert.That(chosen.HasValue, Is.True, "An edible repeat-harvest plant needs a reachable history node.");
            var selection = chosen!.Value;
            var plant = Plant(e, coordinates.GridCoords, selection.Prototype);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var user = e.SpawnEntity(null, coordinates.GridCoords);
            var solutions = e.System<SharedSolutionContainerSystem>();
            ProduceComponent[] Fruits() => e.EntityQuery<ProduceComponent>()
                .Where(p => p.PlantProtoId == selection.Prototype).ToArray();
            void AssertChemistry(GameGenomeForecast expected, ProduceComponent fruit)
            {
                Assert.That(solutions.TryGetSolution(fruit.Owner, fruit.TargetSolution, out _, out var solution), Is.True);
                foreach (var r in expected.AllocatedReagents!)
                    Assert.That(solution!.GetReagentQuantity(new ReagentId(r.Id, null)), Is.EqualTo(r.Amount), r.Id);
            }

            try
            {
                // Establish one real completed crop before studying the history node.
                harvest.DoHarvest(plant, user);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                foreach (var fruit in Fruits())
                    e.DeleteEntity(fruit.Owner);
                var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, selection.Map.RoundSeed,
                    selection.Map.SpeciesId);
                state.OwnedNodes.UnionWith(selection.Quote.NewOwned);
                var original = state.OwnedNodes.ToArray();
                Assert.That(GameGenomeAdapter.TryRead(botany, e, plant, selection.Prototype, out var actual), Is.True);
                var learned = LearnedGenome.ForMap(selection.Map, original);
                var frozen = GameGenomeAdapter.Forecast(actual!, selection.Map, learned, 1);
                config.SetCVar(HarvestCVars.GridLimit, 1);
                holder.ReadyForHarvest = true;
                harvest.DoHarvest(plant, user);
                Assert.That(e.GetComponent<PendingHarvestComponent>(plant).PriorHarvests, Is.EqualTo(1));
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                AssertChemistry(frozen, Fruits().Single());

                // Change only living state; the remaining batch keeps old snapshot and count.
                state.OwnedNodes.Clear();
                state.OwnedNodes.Add("root");
                var retries = 0;
                while (e.HasComponent<PendingHarvestComponent>(plant))
                {
                    Assert.That(++retries, Is.LessThan(30));
                    e.DeleteEntity(Fruits().Single().Owner);
                    harvest.DoHarvest(plant, user);
                    AssertChemistry(frozen, Fruits().Single());
                    if (e.HasComponent<PendingHarvestComponent>(plant))
                        Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                }
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(2));
                e.DeleteEntity(Fruits().Single().Owner);
                state.OwnedNodes.UnionWith(original);

                // Next new crop gets the updated count and authoritative recipe.
                var next = GameGenomeAdapter.Forecast(actual!, selection.Map, learned, 2);
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
                holder.ReadyForHarvest = true;
                harvest.DoHarvest(plant, user);
                foreach (var fruit in Fruits())
                    AssertChemistry(next, fruit);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(3));
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }
}
