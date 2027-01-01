using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorStressTests
{
    [Test]
    public async Task ModerateToxinsUseEffectiveToleranceAndFreezeAcrossEntireRealBatch()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            var botany = e.System<BotanySystem>();
            var plantSystem = e.System<PlantSystem>();
            var trays = e.System<PlantTraySystem>();
            var history = e.System<HarvestLimitSystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var species = new[] { "TomatoPlants", "BlueTomatoPlants", "BloodTomatoPlants", "AmbrosiaVulgarisPlants",
                "AloePlants", "PotatoPlants", "ApplePlants", "OrangePlants", "BananaPlants", "CarrotPlants", "CornPlants",
                "WheatPlants", "LemonPlants", "LimePlants", "CoffeePlants", "CherryPlants", "BerryPlants", "CocoaPlants" };
            (EntProtoId Prototype, GenomeMap Map, HashSet<string> Owned)? chosen = null;
            foreach (var id in species)
            {
                var proto = new EntProtoId(id);
                if (!maps.TryGetMap(id, out var map) || !GameGenomeAdapter.TryRead(botany, e, null, proto, out var baseline) ||
                    baseline?.Recipe == null || baseline.Stats.HarvestMode != HarvestType.Repeat ||
                    baseline.Stats.ToxinsTolerance == null)
                    continue;
                var allowed = map.Nodes.Where(n => n.Kind != NodeKind.Transition && n.PropertyId != "last")
                    .Select(n => n.Id).ToArray();
                foreach (var node in map.Nodes.Where(n => n.PropertyId == "stress"))
                {
                    var owned = new HashSet<string>(StringComparer.Ordinal) { "root" };
                    var quote = GenomePurchase.QuotePathRequirements(map, owned, allowed, node.Id);
                    if (!quote.Accepted)
                        continue;
                    owned.UnionWith(quote.NewOwned);
                    // Select at least one ordinary +1 tolerance node as well. This exercises the
                    // derived tolerance rather than succeeding with the unmodified native number.
                    if (!map.Nodes.Any(n => owned.Contains(n.Id) && n.PropertyId == "toxin"))
                    {
                        foreach (var toxin in map.Nodes.Where(n => n.PropertyId == "toxin"))
                        {
                            var extra = GenomePurchase.QuotePathRequirements(map, owned, allowed, toxin.Id);
                            if (!extra.Accepted)
                                continue;
                            owned.UnionWith(extra.NewOwned);
                            break;
                        }
                    }
                    var candidateLearned = LearnedGenome.ForMap(map, owned);
                    var dry = GameGenomeAdapter.Forecast(baseline, map, candidateLearned, 0, false);
                    var moderate = GameGenomeAdapter.Forecast(baseline, map, candidateLearned, 0, true);
                    if (dry.Projected.Yield < 2 || dry.Projected.HarvestMode != HarvestType.Repeat ||
                        dry.Projected.ToxinsTolerance is not { } tolerance || tolerance <= baseline.Stats.ToxinsTolerance.Value || tolerance >= 99m ||
                        dry.AllocatedReagents == null || moderate.AllocatedReagents == null ||
                        dry.AllocatedReagents.SequenceEqual(moderate.AllocatedReagents))
                        continue;
                    chosen = (proto, map, owned);
                    break;
                }
                if (chosen.HasValue)
                    break;
            }
            Assert.That(chosen.HasValue, Is.True, "A repeat-harvest plant needs both reachable stress and tolerance nodes.");
            var selection = chosen!.Value;
            var tray = e.SpawnEntity("hydroponicsTray", coordinates.GridCoords);
            var plant = e.SpawnEntity(selection.Prototype, coordinates.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Age = 40;
            var user = e.SpawnEntity(null, coordinates.GridCoords);
            var solutions = e.System<SharedSolutionContainerSystem>();
            var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, selection.Map.RoundSeed, selection.Map.SpeciesId);
            Assert.That(GameGenomeAdapter.TryRead(botany, e, plant, selection.Prototype, out var baselineActual), Is.True);
            var actual = baselineActual!;
            var learned = LearnedGenome.ForMap(selection.Map, selection.Owned);
            ProduceComponent[] Fruits() => e.EntityQuery<ProduceComponent>()
                .Where(p => p.PlantProtoId == selection.Prototype).ToArray();
            void SetToxins(float level)
            {
                trays.AdjustToxin(tray, -100f);
                trays.AdjustToxin(tray, level);
                Assert.That(e.GetComponent<PlantTrayComponent>(tray).ToxinLevel, Is.EqualTo(level));
            }
            GameGenomeForecast Expect(bool? moderate) => GameGenomeAdapter.Forecast(actual, selection.Map, learned,
                history.ReadCompletedHarvests(plant), moderate);
            void CheckFruit(GameGenomeForecast expected, ProduceComponent fruit)
            {
                Assert.That(solutions.TryGetSolution(fruit.Owner, fruit.TargetSolution, out _, out var solution), Is.True);
                Assert.That(expected.AllocatedReagents, Is.Not.Null);
                foreach (var r in expected.AllocatedReagents!)
                    Assert.That(solution!.GetReagentQuantity(new ReagentId(r.Id, null)), Is.EqualTo(r.Amount), r.Id);
            }
            void CollectAndClear(GameGenomeForecast expected)
            {
                holder.ReadyForHarvest = true;
                var observed = GameGenomeAdapter.ForecastObservedToxins(actual, selection.Map,
                    LearnedGenome.ForMap(selection.Map, state.OwnedNodes), history.ReadCompletedHarvests(plant),
                    history.ReadReadyToxinLevel(plant));
                Assert.That(observed.AllocatedReagents, Is.EqualTo(expected.AllocatedReagents),
                    "Selector projection must match the ready tray forecast and actual harvested fruit.");
                harvest.DoHarvest(plant, user);
                Assert.That(Fruits(), Is.Not.Empty);
                foreach (var fruit in Fruits())
                {
                    CheckFruit(expected, fruit);
                    e.DeleteEntity(fruit.Owner);
                }
            }

            try
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
                // No learned stress: positive toxins alone never alter crop chemistry.
                SetToxins(1f);
                var ordinary = GameGenomeAdapter.Forecast(actual, selection.Map,
                    LearnedGenome.ForMap(selection.Map, new[] { "root" }), 0, true);
                CollectAndClear(ordinary);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(1));
                state.OwnedNodes.UnionWith(selection.Owned);
                var stats = plantSystem.GetOperationalStats(plant);
                var tolerance = stats.ToxinsTolerance!.Value;
                Assert.That(tolerance, Is.GreaterThan((float)actual.Stats.ToxinsTolerance!.Value));
                // A zero-toxin new crop must not get stress even though the node is learned.
                SetToxins(0);
                CollectAndClear(Expect(false));
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(2));

                // At the exact effective threshold (higher than the base gene) form a new batch
                // on a blocked grid. No product can spawn yet, but its context is already frozen.
                SetToxins(tolerance);
                var frozen = Expect(true);
                config.SetCVar(HarvestCVars.GridLimit, 0);
                holder.ReadyForHarvest = true;
                harvest.DoHarvest(plant, user);
                Assert.That(Fruits(), Is.Empty);
                var pending = e.GetComponent<PendingHarvestComponent>(plant);
                Assert.That(pending.ModerateToxins, Is.True);
                Assert.That(pending.PriorHarvests, Is.EqualTo(2));
                SetToxins(tolerance + 1);
                harvest.DoHarvest(plant, user);
                Assert.That(pending.ModerateToxins, Is.True);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(2));
                config.SetCVar(HarvestCVars.GridLimit, 1);
                harvest.DoHarvest(plant, user);
                CheckFruit(frozen, Fruits().Single());
                SetToxins(0);
                var retries = 0;
                while (e.HasComponent<PendingHarvestComponent>(plant))
                {
                    Assert.That(++retries, Is.LessThan(40));
                    e.DeleteEntity(Fruits().Single().Owner);
                    harvest.DoHarvest(plant, user);
                    CheckFruit(frozen, Fruits().Single());
                }
                e.DeleteEntity(Fruits().Single().Owner);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(3));

                // Excessive toxins in a genuinely new batch do not award stress.
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
                SetToxins(tolerance + 1);
                CollectAndClear(Expect(false));
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(4));

                // A legacy save without the field remains unknown, even when the new tray qualifies.
                SetToxins(tolerance);
                config.SetCVar(HarvestCVars.GridLimit, 0);
                holder.ReadyForHarvest = true;
                harvest.DoHarvest(plant, user);
                e.GetComponent<PendingHarvestComponent>(plant).ModerateToxins = null;
                var legacy = Expect(null);
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
                harvest.DoHarvest(plant, user);
                foreach (var fruit in Fruits()) CheckFruit(legacy, fruit);
                Assert.That(Fruits(), Is.Not.Empty);
                Assert.That(history.ReadCompletedHarvests(plant), Is.EqualTo(5));
                Assert.That(plantSystem.GetOperationalStats(plant), Is.EqualTo(stats));
                Assert.That(GameGenomeAdapter.TryRead(botany, e, plant, selection.Prototype, out var after), Is.True);
                Assert.That(after!.Stats, Is.EqualTo(actual.Stats));
                Assert.That(after.Recipe, Is.EqualTo(actual.Recipe));
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SpeciesReplacementPreservesOldBatchConditionWithoutGivingNewPlantHistory()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var history = e.System<HarvestLimitSystem>();
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var tray = e.SpawnEntity("hydroponicsTray", coordinates.GridCoords);
            var plant = e.SpawnEntity("TomatoPlants", coordinates.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            e.GetComponent<PlantHolderComponent>(plant).Age = 20;
            e.GetComponent<PlantHolderComponent>(plant).ReadyForHarvest = true;
            var user = e.SpawnEntity(null, coordinates.GridCoords);
            try
            {
                trays.AdjustToxin(tray, -100f);
                trays.AdjustToxin(tray, 1f);
                config.SetCVar(HarvestCVars.GridLimit, 0);
                harvest.DoHarvest(plant, user);
                Assert.That(e.GetComponent<PendingHarvestComponent>(plant).ModerateToxins, Is.True);
                trays.AdjustToxin(tray, -100f);
                e.System<PlantMutationSystem>().SpeciesChange(plant, "BlueTomatoPlants");
                var replacement = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
                var pending = e.GetComponent<PendingHarvestComponent>(replacement);
                Assert.That(pending.ModerateToxins, Is.True);
                Assert.That(pending.PlantPrototype.Id, Is.EqualTo("TomatoPlants"));
                Assert.That(pending.CountsTowardCurrentPlant, Is.False);
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
                harvest.DoHarvest(replacement, user);
                Assert.That(e.HasComponent<PendingHarvestComponent>(replacement), Is.False);
                Assert.That(history.ReadCompletedHarvests(replacement), Is.Zero);
                Assert.That(e.EntityQuery<ProduceComponent>().Count(p => p.PlantProtoId?.Id == "TomatoPlants"), Is.EqualTo(2));
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }
}
