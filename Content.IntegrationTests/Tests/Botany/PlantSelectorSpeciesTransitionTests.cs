using System;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorSpeciesTransitionTests
{
    // One possible reagent per test table makes the native mutation API deterministic.
    [TestPrototypes]
    private const string MutationFixtures = @"
- type: weightedRandomFillSolution
  id: SelectorSpeciesTransitionAshTest
  fills:
  - quantity: 1
    weight: 1
    reagents: [Ash]
- type: weightedRandomFillSolution
  id: SelectorSpeciesTransitionIronTest
  fills:
  - quantity: 1
    weight: 1
    reagents: [Iron]
";
    [Test]
    public async Task OrdinarySpeciesChangeRetainsAcquiredGenesButNotSourceNativeGenes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var old = e.SpawnEntity("TomatoPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, old);
            e.System<PlantSystem>().AdjustPotency(old, 13);
            e.EnsureComponent<PlantTraitUnviableComponent>(old);
            var oldGenes = e.GetComponent<PlantComponent>(old);
            var changedPotency = oldGenes.Potency;
            e.System<PlantChemicalsSystem>().AddWasteChemical(old, ["SelectorSpeciesTransitionAshTest"]);
            Assert.That(e.GetComponent<PlantChemicalsComponent>(old).Chemicals.Any(entry =>
                entry.Key.Id == "Ash" && !entry.Value.Inherent), Is.True);
            var selector = e.EnsureComponent<PlantSelectorStateComponent>(old);
            selector.SpeciesId = "TomatoPlants";
            e.System<PlantMutationSystem>().SpeciesChange(old, "BloodTomatoPlants");
            var newer = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(newer, Is.Not.EqualTo(old));
            Assert.That(e.GetComponent<PlantComponent>(newer).Potency, Is.EqualTo(changedPotency));
            Assert.That(e.HasComponent<PlantTraitUnviableComponent>(newer), Is.True);
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(newer), Is.False);
            var recipe = e.GetComponent<PlantChemicalsComponent>(newer);
            Assert.That(recipe.Chemicals.Any(entry => entry.Key.Id == "Ash" && !entry.Value.Inherent), Is.True);
            Assert.That(recipe.SpeciesVariant, Is.Not.Null);
            Assert.That(recipe.Chemicals.Values.Count(q => q.SpeciesOnly?.Id == "BloodTomatoPlants"), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SeedTransitionStagesInheritedGenesAndNewRecipeAndRollsBackBeforeSeal()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var purchase = e.System<PlantSelectorPurchaseSystem>();
            var transition = e.System<PlantSelectorTransitionSystem>();
            var port = (ISelectorTransitionStager) transition;
            var packet = e.SpawnEntity("AmbrosiaVulgarisSeeds", map.GridCoords);
            var seed = e.GetComponent<SeedComponent>(packet);
            var old = botany.EnsureEditableSeedSnapshot((packet, seed))!.Value;
            e.System<PlantSystem>().AdjustPotency(old, 40);
            e.EnsureComponent<PlantTraitUnviableComponent>(old);
            var sourceFields = SelectorSeedFieldState.Read(seed);
            Assert.That(purchase.TryReadView(packet, out var view, out _), Is.True);
            Assert.That(transition.Preflight(view!, "AmbrosiaDeusPlants"), Is.EqualTo(SelectorSpeciesPreflightError.None));
            Assert.That(transition.Preflight(view!, "TomatoPlants"), Is.EqualTo(SelectorSpeciesPreflightError.InvalidTarget));

            Assert.That(port.TryStage(view!, "AmbrosiaDeusPlants", out var first), Is.True);
            Assert.That(SelectorSeedFieldState.Read(seed), Is.EqualTo(sourceFields));
            using (first!)
            {
                Assert.That(first!.TryApply(), Is.True);
                var staged = seed.PlantData!.Value;
                Assert.That(staged, Is.Not.EqualTo(old));
                Assert.That(seed.PlantProtoId.Id, Is.EqualTo("AmbrosiaDeusPlants"));
                Assert.That(e.GetComponent<PlantComponent>(staged).Potency, Is.EqualTo(50));
                Assert.That(e.HasComponent<PlantTraitUnviableComponent>(staged), Is.True);
                var stagedChemicals = e.GetComponent<PlantChemicalsComponent>(staged).Chemicals;
                Assert.That(stagedChemicals.ContainsKey("Omnizine"), Is.True);
                Assert.That(stagedChemicals.ContainsKey("Bicaridine"), Is.False);
                Assert.That(e.HasComponent<PlantSelectorStateComponent>(staged), Is.False);
                first.Dispose(); // No successful debit: pure CAS restores the original fields.
                Assert.That(SelectorSeedFieldState.Read(seed), Is.EqualTo(sourceFields));
                transition.Update(0);
                Assert.That(e.IsQueuedForDeletion(staged), Is.True);
                Assert.That(e.IsQueuedForDeletion(old), Is.False);
            }

            Assert.That(purchase.TryReadView(packet, out view, out _), Is.True);
            Assert.That(port.TryStage(view!, "AmbrosiaDeusPlants", out var second), Is.True);
            EntityUid current;
            using (second!)
            {
                Assert.That(second!.TryApply(), Is.True);
                current = seed.PlantData!.Value;
                second.Seal();
            }
            transition.Update(0);
            var canonical = e.SpawnEntity("AmbrosiaDeusSeeds", map.GridCoords);
            Assert.That(e.GetComponent<MetaDataComponent>(packet).EntityDescription,
                Is.EqualTo(e.GetComponent<MetaDataComponent>(canonical).EntityDescription));
            Assert.That(seed.PlantProtoId.Id, Is.EqualTo("AmbrosiaDeusPlants"));
            Assert.That(seed.PlantData, Is.EqualTo(current));
            Assert.That(e.IsQueuedForDeletion(old), Is.True);
            Assert.That(e.IsQueuedForDeletion(current), Is.False);
            e.DeleteEntity(packet);
            transition.Update(0);
            Assert.That(e.EntityExists(current), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LivingTrayTransitionRetainsAcquiredGeneticsAndPreservesTrayAndChronologicalAge()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("AmbrosiaVulgarisPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            e.System<PlantSystem>().AdjustPotency(plant, 40);
            e.EnsureComponent<PlantTraitKudzuComponent>(plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Age = 12;
            holder.Health = 45;
            holder.ReadyForHarvest = true;
            holder.LastHarvest = 8;
            holder.NextUpdate = TimeSpan.MaxValue;
            e.System<PlantChemicalsSystem>().AddWasteChemical(plant, ["SelectorSpeciesTransitionIronTest"]);
            var oldChemicals=e.GetComponent<PlantChemicalsComponent>(plant).Chemicals;
            Assert.That(oldChemicals.Any(entry => entry.Key.Id == "Iron" && !entry.Value.Inherent), Is.True);
            var pending=e.EnsureComponent<PendingHarvestComponent>(plant);
            pending.Genetics=e.System<BotanySystem>().ClonePlantSnapshotData(plant,plant,inheritSelectorState:true)!.Value;
            pending.PlantPrototype="AmbrosiaVulgarisPlants";
            pending.Products.Add("FoodAmbrosiaVulgaris");
            var trayData = e.GetComponent<PlantTrayComponent>(tray);
            var trays = e.System<PlantTraySystem>();
            trays.AdjustWater(tray, 37 - trayData.WaterLevel);
            trays.AdjustNutrient(tray, 42 - trayData.NutritionLevel);
            var purchase = e.System<PlantSelectorPurchaseSystem>();
            var transition = e.System<PlantSelectorTransitionSystem>();
            var port = (ISelectorTransitionStager) transition;
            Assert.That(purchase.TryReadView(plant, out var view, out _), Is.True);
            var state = e.EnsureComponent<PlantSelectorStateComponent>(plant);
            state.RoundSeed = view!.Map.RoundSeed;
            state.SpeciesId = view.Map.SpeciesId;
            var edge = view.Map.Edges.First(e => e.From == "root" || e.To == "root");
            state.OwnedNodes = new() { "root", edge.From == "root" ? edge.To : edge.From };
            Assert.That(purchase.TryReadView(plant, out view, out _), Is.True);
            Assert.That(transition.Preflight(view!, "TomatoPlants"), Is.EqualTo(SelectorSpeciesPreflightError.InvalidTarget));
            Assert.That(transition.Preflight(view!, "AmbrosiaDeusPlants"), Is.EqualTo(SelectorSpeciesPreflightError.None));
            Assert.That(port.TryStage(view!, "AmbrosiaDeusPlants", out var stage), Is.True);
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(plant));
            Assert.That(stage!.TryApply(), Is.True);
            var failed = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(failed, Is.Not.EqualTo(plant));
            stage.Dispose();
            transition.Update(0);
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(plant));
            Assert.That(e.IsQueuedForDeletion(failed), Is.True);
            Assert.That(e.GetComponent<PlantComponent>(plant).Potency, Is.EqualTo(50));
            Assert.That(holder.Health, Is.EqualTo(45));
            Assert.That(state.OwnedNodes.Count, Is.EqualTo(2));
            Assert.That(e.HasComponent<PendingHarvestComponent>(plant),Is.True);
            Assert.That(oldChemicals.ContainsKey("Iron"),Is.True);

            Assert.That(purchase.TryReadView(plant, out view, out _), Is.True);
            Assert.That(port.TryStage(view!, "AmbrosiaDeusPlants", out stage), Is.True);
            Assert.That(stage!.TryApply(), Is.True);
            var result = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            stage.Seal();
            stage.Dispose();
            transition.Update(0);
            Assert.That(e.IsQueuedForDeletion(plant), Is.True);
            Assert.That(e.IsQueuedForDeletion(result), Is.False);
            Assert.That(e.GetComponent<TransformComponent>(result).ParentUid, Is.EqualTo(tray));
            Assert.That(e.GetComponent<MetaDataComponent>(result).EntityPrototype!.ID, Is.EqualTo("AmbrosiaDeusPlants"));
            var genes = e.GetComponent<PlantComponent>(result);
            Assert.That(genes.Potency, Is.EqualTo(50));
            Assert.That(e.HasComponent<PlantTraitKudzuComponent>(result), Is.True);
            var chemicals = e.GetComponent<PlantChemicalsComponent>(result).Chemicals;
            Assert.That(chemicals.ContainsKey("Omnizine"), Is.True);
            Assert.That(chemicals.ContainsKey("Bicaridine"), Is.False);
            Assert.That(chemicals.ContainsKey("Iron"), Is.True);
            Assert.That(chemicals, Is.Not.SameAs(oldChemicals));
            Assert.That(e.HasComponent<PendingHarvestComponent>(result),Is.False);
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(result), Is.False);
            Assert.That(e.GetComponent<PlantHolderComponent>(result).Age, Is.EqualTo(12));
            Assert.That(e.GetComponent<PlantHolderComponent>(result).Health, Is.EqualTo(genes.Endurance));
            Assert.That(e.GetComponent<PlantHolderComponent>(result).ReadyForHarvest, Is.False);
            Assert.That(e.GetComponent<PlantHolderComponent>(result).LastHarvest, Is.EqualTo(12));
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).WaterLevel, Is.EqualTo(37));
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).NutritionLevel, Is.EqualTo(42));
            Assert.That(purchase.TryReadView(result, out var after, out _), Is.True);
            Assert.That(after!.Map.SpeciesId, Is.EqualTo("AmbrosiaDeusPlants"));
            Assert.That(after.Owned, Is.EquivalentTo(new[] { "root" }));
        });
        await pair.CleanReturnAsync();
    }
}
