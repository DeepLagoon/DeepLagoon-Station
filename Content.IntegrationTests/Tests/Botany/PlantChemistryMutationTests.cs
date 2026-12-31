using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantChemistryMutationTests
{
    [TestPrototypes]
    private const string ChemicalMutationTables = """
        - type: weightedRandomFillSolution
          id: DLTestWasteMinAsh
          fills:
          - quantity: 1
            weight: 1
            reagents: [Ash]
        - type: weightedRandomFillSolution
          id: DLTestWasteMinLegacySugar
          fills:
          - quantity: 1
            weight: 1
            reagents: [Sugar]
        """;

    [Test]
    public void InitialWasteAndExactBounds()
    {
        foreach (var max in new[] { 1, 2, 3, 4 })
        foreach (var divisor in Enumerable.Range(30, 71))
        {
            var q = PlantChemistryMutationRules.CreateWaste(max, divisor);
            Assert.That(q.Min, Is.EqualTo(FixedPoint2.New(1)));
            Assert.That(q.Max, Is.EqualTo(FixedPoint2.New(max)));
            Assert.That(q.PotencyDivisor, Is.EqualTo(divisor));
            Assert.That(q.Inherent, Is.False);
            Assert.That(q.SpeciesOnly, Is.Null);
            Assert.That(q.MutationBaselineSet, Is.True);
            Assert.That(q.MutationBaselineMin, Is.EqualTo(q.Min));
            Assert.That(q.MutationBaselineMax, Is.EqualTo(q.Max));
            Assert.That(q.MutationBaselineDivisor, Is.EqualTo(divisor));
            foreach (var potency in new[] { 0f, 1f, 5f, 10f })
            {
                var expected = FixedPoint2.Min(q.Max, FixedPoint2.New(1) + FixedPoint2.New(potency / divisor));
                Assert.That(PlantProduceChemistry.TryGetNativeAmount(q, potency, out var actual), Is.True);
                Assert.That(actual, Is.EqualTo(expected));
                Assert.That(actual, Is.GreaterThanOrEqualTo(FixedPoint2.New(1)));
            }
        }
        var allowed = new[] { "Ash", "Mopwata", "Vomit", "Ash" };
        var existing = new HashSet<string> { "Ash", "Vomit" };
        Assert.That(PlantChemistryMutationRules.ChooseAbsent(allowed, existing, _ => 0), Is.EqualTo("Mopwata"));
        existing.Add("Mopwata");
        Assert.That(PlantChemistryMutationRules.ChooseAbsent(allowed, existing, _ => 0), Is.Null);
    }

    [TestCase("TomatoPlants", "FoodTomato")]
    [TestCase("DLThermoaloePlants", "DLThermoaloeLeaf")]
    public async Task WasteMinimumMatchesAnalyzerAndActualFruitWithoutChangingOtherReagents(string species, string product)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var chemistry = e.System<PlantChemicalsSystem>();
            var plant = e.SpawnEntity(species, map.GridCoords);
            var genes = e.GetComponent<PlantComponent>(plant);
            var recipe = e.GetComponent<PlantChemicalsComponent>(plant);
            const float potency = 5f;
            e.System<PlantSystem>().AdjustPotency(plant, potency - genes.Potency);
            Assert.That(genes.Potency, Is.EqualTo(potency));

            // The legacy, non-waste acquisition path deliberately retains its smaller minimum.
            chemistry.MutateRandomChemical((plant, recipe), ["DLTestWasteMinLegacySugar"]);
            Assert.That(recipe.Chemicals["Sugar"].Inherent, Is.False);
            Assert.That(recipe.Chemicals["Sugar"].Min, Is.EqualTo(FixedPoint2.New(.2f)));
            var before = recipe.Chemicals.ToDictionary(entry => entry.Key, entry => entry.Value);
            if (species == "DLThermoaloePlants")
                Assert.That(before["DLBotanicalThermogel"].SpeciesOnly?.Id, Is.EqualTo(species));

            // Deterministic identity, genuine ordinary waste addition and its random curve.
            chemistry.AddWasteChemical((plant, recipe), ["DLTestWasteMinAsh"]);
            Assert.That(recipe.Chemicals.Count, Is.EqualTo(before.Count + 1));
            var waste = recipe.Chemicals["Ash"];
            Assert.That(waste.Min, Is.EqualTo(FixedPoint2.New(1)));
            Assert.That(waste.Max, Is.InRange(FixedPoint2.New(1), FixedPoint2.New(4)));
            Assert.That(waste.PotencyDivisor, Is.InRange(30f, 100f));
            chemistry.AddWasteChemical((plant, recipe), ["DLTestWasteMinAsh"]);
            Assert.That(recipe.Chemicals.Count, Is.EqualTo(before.Count + 1));
            Assert.That(recipe.Chemicals["Ash"], Is.EqualTo(waste));
            foreach (var (id, quantity) in before)
                Assert.That(recipe.Chemicals[id], Is.EqualTo(quantity));

            var expected = before.ToDictionary(entry => entry.Key.Id, entry => entry.Value.GetAmount(potency));
            expected["Ash"] = FixedPoint2.Min(waste.Max, FixedPoint2.New(1) + FixedPoint2.New(potency / waste.PotencyDivisor));
            Assert.That(expected["Ash"], Is.InRange(FixedPoint2.New(1), FixedPoint2.New(1.16f)));
            var analyzer = e.System<PlantAnalyzerSystem>();
            var build = typeof(PlantAnalyzerSystem).GetMethod("BuildAnalyzerState", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var forecast = (BotanyAnalyzerState)build.Invoke(analyzer, [plant, plant, new EntProtoId(species), null])!;
            Assert.That(forecast.HasComposition, Is.True);
            Assert.That(forecast.Chemicals, Is.EquivalentTo(expected));

            e.System<BotanySystem>().SpawnGrownProduct(plant, species, product, map.GridCoords, Vector2.Zero);
            var fruit = e.EntityQuery<ProduceComponent>().Single(f => f.PlantProtoId?.Id == species && f.PlantData != null);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(fruit.Owner, fruit.TargetSolution, out _, out var solution), Is.True);
            Assert.That(solution!.Contents.Count, Is.EqualTo(expected.Count));
            foreach (var (id, amount) in expected)
                Assert.That(solution.GetTotalPrototypeQuantity(id), Is.EqualTo(amount), id);
            Assert.That(solution.Volume.Value, Is.EqualTo(expected.Values.Sum(amount => amount.Value)));
            Assert.That(e.GetComponent<PlantChemicalsComponent>(fruit.PlantData!.Value).Chemicals,
                Is.EquivalentTo(recipe.Chemicals));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public void AdjustmentsCannotCompoundBaselineOrInvert()
    {
        var q = new PlantChemQuantity { Min=FixedPoint2.New(10), Max=FixedPoint2.New(20), PotencyDivisor=50, Inherent=true };
        for (var i = 0; i < 100; i++)
        {
            q = PlantChemistryMutationRules.Adjust(q, 0, true);
            q = PlantChemistryMutationRules.Adjust(q, 1, true);
        }
        Assert.That(q.Min, Is.EqualTo(FixedPoint2.New(11)));
        Assert.That(q.Max, Is.EqualTo(FixedPoint2.New(22)));
        Assert.That(q.Inherent, Is.True);
        Assert.That(PlantChemistryMutationRules.Adjust(q, 2, true).PotencyDivisor, Is.EqualTo(55));
        q = PlantChemistryMutationRules.Adjust(PlantChemistryMutationRules.Adjust(q, 2, true), 2, true);
        Assert.That(q.PotencyDivisor, Is.EqualTo(60).Within(.00001));
        for (var i = 0; i < 100; i++)
        {
            q = PlantChemistryMutationRules.Adjust(q, 0, false);
            q = PlantChemistryMutationRules.Adjust(q, 1, false);
            q = PlantChemistryMutationRules.Adjust(q, 2, false);
        }
        Assert.That(q.Min, Is.EqualTo(FixedPoint2.Zero));
        Assert.That(q.Max, Is.EqualTo(FixedPoint2.Zero));
        Assert.That(q.PotencyDivisor, Is.GreaterThan(0));
        var tied = new PlantChemQuantity { Min=FixedPoint2.New(1), Max=FixedPoint2.New(1), PotencyDivisor=0 };
        Assert.That(PlantChemistryMutationRules.Adjust(tied, 0, true).Min, Is.EqualTo(FixedPoint2.New(1)));
        Assert.That(PlantChemistryMutationRules.Adjust(tied, 1, false).Max, Is.EqualTo(FixedPoint2.New(1)));
    }

    [Test]
    public void UltraRareDeletionUsesIndependentDiscreteRolls()
    {
        var calls = 0;
        Assert.That(PlantChemistryMutationRules.RareDeletion(max => { Assert.That(max, Is.EqualTo(65536)); calls++; return 0; }), Is.True);
        Assert.That(calls, Is.EqualTo(3));
        calls = 0;
        Assert.That(PlantChemistryMutationRules.RareDeletion(_ => ++calls == 3 ? 1 : 0), Is.False);
        Assert.That(1d / (65536d * 65536d * 65536d) * 100d, Is.LessThan(1e-11));
    }
    [Test]
    public void SlipperyPersistentEffectTogglesOnlyForOrdinaryMutagen()
    {
        var mutations = new List<RandomPlantMutation>();
        var slippery = new RandomPlantMutation { Name = "Slippery", Persists = true, AppliesToPlant = false };
        PlantMutationSystem.UpdatePersistedMutation(mutations, slippery, ordinary: true);
        Assert.That(mutations, Has.Count.EqualTo(1));
        PlantMutationSystem.UpdatePersistedMutation(mutations, slippery, ordinary: true);
        Assert.That(mutations, Is.Empty);
        PlantMutationSystem.UpdatePersistedMutation(mutations, slippery, ordinary: false);
        PlantMutationSystem.UpdatePersistedMutation(mutations, slippery, ordinary: false);
        Assert.That(mutations, Has.Count.EqualTo(1));
        var unrelated = new RandomPlantMutation { Name = "Unrelated", Persists = true };
        PlantMutationSystem.UpdatePersistedMutation(mutations, unrelated, ordinary: true);
        PlantMutationSystem.UpdatePersistedMutation(mutations, unrelated, ordinary: true);
        Assert.That(mutations, Has.Count.EqualTo(2));
    }
    [Test]
    public void FertilizerOnlyImprovesExistingFoodMinimum()
    {
        Assert.That(new[] { "Nutriment", "Vitamin", "Protein" }.All(PlantChemistryMutationRules.IsFood), Is.True);
        Assert.That(new[] { "Ichor", "Blood", "Water", "Omnizine", "Ash" }.Any(PlantChemistryMutationRules.IsFood), Is.False);
        var original = new PlantChemQuantity { Min=FixedPoint2.New(1), Max=FixedPoint2.New(5), PotencyDivisor=20 };
        var q = original;
        for (var i = 0; i < 10; i++)
            q = PlantChemistryMutationRules.ImproveFoodMinimum(q);
        Assert.That(q.Min, Is.EqualTo(FixedPoint2.New(5)));
        Assert.That(q.Max, Is.EqualTo(original.Max));
        Assert.That(q.PotencyDivisor, Is.EqualTo(original.PotencyDivisor));
        // A later upward ordinary mutation must not reset an earned food minimum.
        Assert.That(PlantChemistryMutationRules.Adjust(q, 0, true).Min, Is.EqualTo(q.Min));
        Assert.That(PlantChemistryMutationRules.Adjust(q, 0, false).Min, Is.EqualTo(FixedPoint2.New(4.5f)));
    }
}
