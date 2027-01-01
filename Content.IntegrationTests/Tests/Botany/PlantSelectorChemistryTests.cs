using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorChemistryTests
{
    [Test]
    public async Task GrownProductUsesSavedGeneticsAndStaleRoundFallsBackToNativeRecipe()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var maps = e.System<PlantSelectorMapSystem>();

            // Use the actual round's generated map rather than injecting a fake map into
            // production. Find an applicable group modifier among common edible species.
            var species = new[] { "AmbrosiaVulgarisPlants", "AloePlants", "TomatoPlants", "PotatoPlants",
                "WheatPlants", "CornPlants", "CarrotPlants", "ApplePlants", "OrangePlants", "BananaPlants" };
            (EntProtoId Prototype, GenomeMap Map, PurchaseQuote Quote)? chosen = null;
            foreach (var id in species)
            {
                if (!maps.TryGetMap(id, out var map) ||
                    !GameGenomeAdapter.TryRead(botany, e, null, new EntProtoId(id), out var baseline) ||
                    baseline?.Recipe == null ||
                    !botany.TryGetPlantComponent<PlantDataComponent>(null, new EntProtoId(id), out var data) ||
                    data.ProductPrototypes.Count == 0)
                    continue;
                var all = map.Nodes.Where(n => n.Kind != NodeKind.Transition).Select(n => n.Id).ToArray();
                var root = new HashSet<string>(StringComparer.Ordinal) { "root" };
                foreach (var node in map.Nodes.Where(n => n.PropertyId is { } property &&
                    EffectCatalog.ById.TryGetValue(property, out var effect) && effect.Terms.Any(t =>
                        !t.NeedsGameplayHook && t.Operation != EffectOp.HarvestLinear &&
                        t.Target is EffectTarget.ExistingSubstances or EffectTarget.ExistingFoodSubstances or
                            EffectTarget.ExistingOtherSubstances)))
                {
                    var quote = GenomePurchase.QuotePathRequirements(map, root, all, node.Id);
                    if (!quote.Accepted)
                        continue;
                    var forecast = GameGenomeAdapter.Forecast(baseline, map,
                        LearnedGenome.ForMap(map, root.Concat(quote.NewOwned)));
                    if (forecast.AllocatedReagents == null || forecast.Reagents == null ||
                        !forecast.AllocatedReagents.Any(r => r.Amount.Value / 100m !=
                            forecast.Reagents.First(n => n.Id == r.Id).AfterPotency))
                        continue;
                    chosen = (new EntProtoId(id), map, quote);
                    break;
                }
                if (chosen.HasValue)
                    break;
            }

            Assert.That(chosen.HasValue, Is.True, "Current maps need an applicable edible-plant chemistry modifier.");
            var selection = chosen!.Value;
            var plant = e.SpawnEntity(selection.Prototype, coordinates.GridCoords);
            var dataComponent = e.GetComponent<PlantDataComponent>(plant);
            var recipe = e.GetComponent<PlantChemicalsComponent>(plant).Chemicals.ToArray();
            var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, selection.Map.RoundSeed,
                selection.Map.SpeciesId);
            state.OwnedNodes.UnionWith(selection.Quote.NewOwned);
            // Same snapshot path as the real deferred harvest: later live state changes
            // must not change either the pending genotype or its derived production.
            var saved = botany.ClonePlantSnapshotData(plant, plant, inheritSelectorState: true)!.Value;
            state.OwnedNodes.Clear();
            state.OwnedNodes.Add("root");

            Assert.That(GameGenomeAdapter.TryRead(botany, e, saved, selection.Prototype, out var savedBaseline), Is.True);
            var savedState = e.GetComponent<PlantSelectorStateComponent>(saved);
            var expected = GameGenomeAdapter.Forecast(savedBaseline!, selection.Map,
                LearnedGenome.ForMap(selection.Map, savedState.OwnedNodes));
            Assert.That(expected.AllocatedReagents, Is.Not.Null);
            botany.SpawnGrownProduct(saved, selection.Prototype, dataComponent.ProductPrototypes[0],
                coordinates.GridCoords, Vector2.Zero);
            var produce = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId == selection.Prototype);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(produce.Owner, produce.TargetSolution, out _, out var solution), Is.True);
            foreach (var r in expected.AllocatedReagents!)
                Assert.That(solution!.GetReagentQuantity(new ReagentId(r.Id, null)), Is.EqualTo(r.Amount), r.Id);
            Assert.That(solution!.Contents.Select(r => r.Reagent.Prototype.Id),
                Is.EquivalentTo(expected.AllocatedReagents.Where(r => r.Amount.Value > 0).Select(r => r.Id)));
            Assert.That(e.GetComponent<PlantChemicalsComponent>(plant).Chemicals, Is.EquivalentTo(recipe));
            Assert.That(e.GetComponent<PlantChemicalsComponent>(saved).Chemicals, Is.EquivalentTo(recipe));

            savedState.RoundSeed = "old-round";
            botany.SpawnGrownProduct(saved, selection.Prototype, dataComponent.ProductPrototypes[0],
                coordinates.GridCoords, Vector2.Zero);
            var staleFruit = e.EntityQuery<ProduceComponent>().Single(p =>
                p.PlantProtoId == selection.Prototype && p.Owner != produce.Owner);
            Assert.That(solutions.TryGetSolution(staleFruit.Owner, staleFruit.TargetSolution, out _, out var native), Is.True);
            var potency = e.GetComponent<PlantComponent>(saved).Potency;
            foreach (var (id, quantity) in recipe)
                Assert.That(native!.GetReagentQuantity(new ReagentId(id.Id, null)),
                    Is.EqualTo(quantity.GetAmount(potency)), id.Id);
        });
        await pair.CleanReturnAsync();
    }
}
