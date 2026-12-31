#nullable enable annotations

using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorOperationalTests
{
    private static readonly string[] Species = ["AmbrosiaVulgarisPlants", "AmbrosiaDeusPlants",
        "PotatoPlants", "TomatoPlants", "WheatPlants", "BananaPlants", "AloePlants", "CoffeePlants", "CornPlants"];

    private static (GenomeMap Map, GenomeNode[] Nodes)? FindNodes(IEntityManager e, string[] properties,
        Func<string, bool>? eligible = null)
    {
        var maps = e.System<PlantSelectorMapSystem>();
        foreach (var species in Species)
        {
            if (eligible is not null && !eligible(species) || !maps.TryGetMap(species, out var map))
                continue;
            var nodes = properties.Select(id => map.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Minor &&
                n.PropertyId == id)).ToArray();
            if (nodes.All(n => n != null))
                return (map, nodes.Select(n => n!).ToArray());
        }
        return null;
    }

    [Test]
    public async Task GrowthUsesOperationalThresholdsAndDoesNotCloneProjection()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var selection = FindNodes(e, ["mature", "interval"]);
            if (selection is not { } found)
            {
                Assert.Ignore("The generated round lacks the paired fixture properties.");
                return;
            }
            var plant = e.SpawnEntity(found.Map.SpeciesId, testMap.GridCoords);
            var tray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var system = e.System<PlantSystem>();
            var genes = e.GetComponent<PlantComponent>(plant);
            system.AdjustMaturation(plant, 10 - genes.Maturation);
            system.AdjustProduction(plant, 3 - genes.Production);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Age = 9;
            holder.LastHarvest = 6;
            holder.ReadyForHarvest = false;
            holder.SkipAging = 100; // Keep physical age fixed while testing the growth event.
            var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, found.Map.RoundSeed, found.Map.SpeciesId);
            foreach (var node in found.Nodes)
                state.OwnedNodes.Add(node.Id);

            var grow = new PlantGrowEvent(tray);
            e.EventBus.RaiseLocalEvent(plant, ref grow);
            Assert.That(holder.ReadyForHarvest, Is.True, "Age 9 is mature and 3 elapsed ticks exceed effective Production 2.");
            Assert.That(genes.Maturation, Is.EqualTo(10));
            Assert.That(genes.Production, Is.EqualTo(3));
            var projection = e.GetComponent<PlantSelectorGrowthProjectionComponent>(plant);
            Assert.That(projection.Active, Is.True);
            Assert.That(projection.Maturation, Is.EqualTo(9));
            Assert.That(projection.Production, Is.EqualTo(2));
            Assert.That(system.GetGrowthStageValue(plant, operational: true), Is.EqualTo(genes.GrowthStages));
            Assert.That(system.GetGrowthStageValue(plant), Is.LessThan(genes.GrowthStages));

            var snapshot = e.System<BotanySystem>().ClonePlantSnapshotData(plant, cloneLifecycle: true,
                inheritSelectorState: false)!.Value;
            Assert.That(e.HasComponent<PlantSelectorGrowthProjectionComponent>(snapshot), Is.False);
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(snapshot), Is.False);
            Assert.That(e.GetComponent<PlantComponent>(snapshot).Maturation, Is.EqualTo(10));
            e.System<BotanySystem>().DeletePlantSnapshot(snapshot);

            state.RoundSeed = "old-round";
            holder.LastHarvest = 6;
            holder.ReadyForHarvest = false;
            holder.Age = 9;
            e.EventBus.RaiseLocalEvent(plant, ref grow);
            Assert.That(holder.ReadyForHarvest, Is.False);
            Assert.That(projection.Active, Is.False);
            Assert.That(system.GetOperationalStats(plant).Maturation, Is.EqualTo(10));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PotencyFiftyPlusFiveUsesNativeRecipeWithoutChangingOrdinarySnapshotGenes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            bool HasPotencySensitiveRecipe(string species) =>
                botany.TryGetPlantComponent<PlantChemicalsComponent>(null, species, out var recipe)
                && recipe.Chemicals.Any(kv => kv.Value.GetAmount(50) != kv.Value.GetAmount(55));
            var selection = FindNodes(e, ["pot"], HasPotencySensitiveRecipe);
            if (selection is not { } found)
            {
                Assert.Ignore("The generated round lacks a potency node for a potency-sensitive produce fixture.");
                return;
            }

            var plant = e.SpawnEntity(found.Map.SpeciesId, testMap.GridCoords);
            var genes = e.GetComponent<PlantComponent>(plant);
            var system = e.System<PlantSystem>();
            system.AdjustPotency(plant, 50 - genes.Potency);
            var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, found.Map.RoundSeed, found.Map.SpeciesId);
            state.OwnedNodes.Add(found.Nodes[0].Id);
            Assert.That(system.GetOperationalStats(plant).Potency, Is.EqualTo(55));
            var recipe = e.GetComponent<PlantChemicalsComponent>(plant).Chemicals.ToArray();

            botany.SpawnProduce(plant, testMap.GridCoords, 1);
            var produce = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == found.Map.SpeciesId);
            var snapshot = produce.PlantData!.Value;
            Assert.That(e.GetComponent<PlantComponent>(plant).Potency, Is.EqualTo(50));
            Assert.That(e.GetComponent<PlantComponent>(snapshot).Potency, Is.EqualTo(50));
            Assert.That(e.HasComponent<PlantSelectorGrowthProjectionComponent>(snapshot), Is.False);
            Assert.That(e.System<SharedSolutionContainerSystem>().TryGetSolution(produce.Owner, produce.TargetSolution,
                out _, out var solution), Is.True);
            foreach (var (id, quantity) in recipe)
                Assert.That(solution!.GetReagentQuantity(new ReagentId(id.Id, null)), Is.EqualTo(quantity.GetAmount(55)));
            Assert.That(solution!.Contents.Select(c => c.Reagent.Prototype.Id),
                Is.SubsetOf(recipe.Select(kv => kv.Key.Id)));
        });
        await pair.CleanReturnAsync();
    }
}
