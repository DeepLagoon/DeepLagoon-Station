using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectiveSynthesisTests
{
    [Test]
    public async Task PurchaseAssignmentRollsBackAndClonesPersist()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var chemistry = e.System<PlantChemicalsSystem>();
            var snapshots = e.System<BotanySnapshotSystem>();
            var plant = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var clone = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var component = e.GetComponent<PlantChemicalsComponent>(plant);
            var selected = component.Chemicals.Keys.First().Id;
            var original = component.Chemicals.ToDictionary(entry => entry.Key, entry => entry.Value);
            Assert.That(chemistry.PrepareSynthesis(plant, "TomatoPlants", "not-a-reagent"), Is.Null);
            var plan = chemistry.PrepareSynthesis(plant, "TomatoPlants", selected)!;
            Assert.That(chemistry.TryApplySynthesis(plan), Is.True);
            Assert.That(component.SynthesisLocked, Is.True);
            Assert.That(component.Chemicals.Count, Is.EqualTo(1));
            Assert.That(chemistry.TryApplySynthesis(plan), Is.False);
            foreach (var potency in new[] { 0f, 20f, 50f, 100f })
                Assert.That(component.Chemicals.Values.Single().GetAmount(potency).Value,
                    Is.EqualTo(original.Values.Sum(q => q.GetAmount(potency).Value)));
            chemistry.RollbackSynthesis(plan);
            Assert.That(component.SynthesisLocked, Is.False);
            Assert.That(component.Chemicals, Is.EquivalentTo(original));
            Assert.That(chemistry.TryApplySynthesis(plan), Is.True);
            chemistry.PublishSynthesis(plan);
            var donor = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var donorChemistry = e.GetComponent<PlantChemicalsComponent>(donor);
            var donorBefore = donorChemistry.Chemicals.ToDictionary(entry => entry.Key, entry => entry.Value);
            var fromSynthesized = new PlantCrossPollinateEvent(plant, "TomatoPlants");
            e.EventBus.RaiseLocalEvent(donor, ref fromSynthesized);
            Assert.That(donorChemistry.Chemicals, Is.EquivalentTo(donorBefore));
            var toSynthesized = new PlantCrossPollinateEvent(donor, "TomatoPlants");
            e.EventBus.RaiseLocalEvent(plant, ref toSynthesized);
            Assert.That(component.Chemicals.Count, Is.EqualTo(1));
            Assert.That(component.Chemicals.Keys.Single().Id, Is.EqualTo(selected));
            snapshots.CloneComponents(plant, clone, lifecycle: true, inheritSelectorState: true);
            var cloned = e.GetComponent<PlantChemicalsComponent>(clone);
            Assert.That(cloned.SynthesisLocked, Is.True);
            Assert.That(cloned.Chemicals.Keys.Single().Id, Is.EqualTo(selected));
            Assert.That(chemistry.PrepareSynthesis(clone, "TomatoPlants", selected), Is.Null);
            Assert.That(cloned.Chemicals.Values.Single().GetAmount(100f),
                Is.EqualTo(component.Chemicals.Values.Single().GetAmount(100f)));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task PurchaseAfterActualWasteMutationAndCrossPollinationConservesAllChemistryAndHarvest(bool chooseAcquired)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var chemistry = e.System<PlantChemicalsSystem>();
            var plant = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var donor = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var component = e.GetComponent<PlantChemicalsComponent>(plant);
            var donorChemistry = e.GetComponent<PlantChemicalsComponent>(donor);
            // The very same production APIs used by ordinary mutation and swabs.
            chemistry.AddWasteChemical((donor, donorChemistry), ["RandomPickBotanyGeneralReagent"]);
            var imported = donorChemistry.Chemicals.Single(entry => !entry.Value.Inherent).Key;
            for (var i = 0; i < 64 && !component.Chemicals.Any(entry => entry.Key == imported); i++)
            {
                var pollen = new PlantCrossPollinateEvent(donor, "TomatoPlants");
                e.EventBus.RaiseLocalEvent(plant, ref pollen);
            }
            Assert.That(component.Chemicals.Any(entry => entry.Key == imported), Is.True);
            Assert.That(component.Chemicals[imported].Inherent, Is.False);
            chemistry.AddWasteChemical((plant, component), ["RandomPickBotanyGeneralReagent"]);
            Assert.That(component.Chemicals.Count(entry => !entry.Value.Inherent), Is.EqualTo(2));
            // Quantities are read from the actual live genes after mutation, not
            // from a species template. Use non-default potency to test real produce.
            chemistry.AdjustExistingChemical((plant, component));
            var plants = e.System<PlantSystem>();
            plants.AdjustPotency(plant, 40);
            var potencyAtPurchase = e.GetComponent<PlantComponent>(plant).Potency;
            var donorPotency = e.GetComponent<PlantComponent>(donor).Potency;
            Assert.That(donorPotency, Is.Not.EqualTo(potencyAtPurchase));
            var original = component.Chemicals.ToArray();
            var originalNative = original.Where(entry => entry.Value.Inherent).ToArray();
            Assert.That(originalNative, Is.Not.Empty);
            Assert.That(original.Where(entry => !entry.Value.Inherent).Sum(entry => entry.Value.GetAmount(potencyAtPurchase).Value), Is.GreaterThan(0));
            var selected = chooseAcquired ? imported.Id : originalNative[0].Key.Id;
            var plan = chemistry.PrepareSynthesis(plant, "TomatoPlants", selected);
            Assert.That(plan, Is.Not.Null);
            Assert.That(chemistry.TryApplySynthesis(plan!), Is.True);
            Assert.That(component.Chemicals.Keys.Single().Id, Is.EqualTo(selected));
            var consolidated = component.Chemicals.Values.Single();
            Assert.That(consolidated.Inherent, Is.True);
            Assert.That(consolidated.SpeciesOnly?.Id, Is.EqualTo("TomatoPlants"));
            Assert.That(consolidated.SynthesisTerms!.Length, Is.EqualTo(original.Length));
            Assert.That(component.SynthesisLocked, Is.True);
            Assert.That(chemistry.PrepareSynthesis(plant, "TomatoPlants", selected), Is.Null);
            Assert.That(chemistry.TryApplySynthesis(plan!), Is.False);
            foreach (var potency in new[] { 0f, 20f, 50f, 100f })
                Assert.That(consolidated.GetAmount(potency).Value,
                    Is.EqualTo(original.Sum(entry => entry.Value.GetAmount(potency).Value)));

            chemistry.PublishSynthesis(plan!);
            chemistry.AddWasteChemical((plant, component), ["RandomPickBotanyGeneralReagent"]);
            var donorPollen = new PlantCrossPollinateEvent(donor, "TomatoPlants");
            e.EventBus.RaiseLocalEvent(plant, ref donorPollen);
            Assert.That(component.Chemicals.Count, Is.EqualTo(1));
            Assert.That(component.Chemicals.Values.Single(), Is.EqualTo(consolidated));

            // Selective synthesis locks chemical identities, not the ordinary
            // potency gene. The post-purchase pollination can inherit donor potency.
            var finalPotency = e.GetComponent<PlantComponent>(plant).Potency;
            Assert.That(finalPotency, Is.EqualTo(potencyAtPurchase).Or.EqualTo(donorPotency));

            // Prove conservation in native produce at both actual potency values,
            // independent of which ordinary gene the random pollination inherited.
            var botany = e.System<BotanySystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            AssertHarvest(finalPotency);
            var otherPotency = finalPotency == potencyAtPurchase ? donorPotency : potencyAtPurchase;
            plants.AdjustPotency(plant, otherPotency - finalPotency);
            Assert.That(e.GetComponent<PlantComponent>(plant).Potency, Is.EqualTo(otherPotency));
            Assert.That(component.Chemicals.Values.Single(), Is.EqualTo(consolidated));
            AssertHarvest(otherPotency);

            void AssertHarvest(float potency)
            {
                // Compute independently from all the pre-synthesis curves at
                // the crop's actual potency, not from the consolidated output.
                var expectedHarvest = FixedPoint2.FromCents(original.Sum(entry => entry.Value.GetAmount(potency).Value));
                botany.SpawnGrownProduct(plant, "TomatoPlants", "FoodTomato", map.GridCoords, Vector2.Zero);
                var grown = new List<(EntityUid Uid, ProduceComponent Produce)>();
                var query = e.EntityQueryEnumerator<ProduceComponent>();
                while (query.MoveNext(out var uid, out var candidate))
                {
                    if (candidate.PlantProtoId?.Id == "TomatoPlants" && candidate.PlantData.HasValue)
                        grown.Add((uid, candidate));
                }
                var (produceUid, produce) = grown.Single();
                Assert.That(solutions.TryGetSolution(produceUid, produce.TargetSolution, out _, out var solution), Is.True);
                Assert.That(solution!.Contents.Count, Is.EqualTo(1));
                Assert.That(solution.GetTotalPrototypeQuantity(selected), Is.EqualTo(expectedHarvest));
                Assert.That(solution.Volume, Is.EqualTo(expectedHarvest));
                var offspringUid = produce.PlantData!.Value;
                var offspring = e.GetComponent<PlantChemicalsComponent>(offspringUid);
                Assert.That(e.GetComponent<PlantComponent>(offspringUid).Potency, Is.EqualTo(potency));
                Assert.That(offspring.SynthesisLocked, Is.True);
                Assert.That(offspring.Chemicals.Keys.Single().Id, Is.EqualTo(selected));
                Assert.That(chemistry.PrepareSynthesis(offspringUid, "TomatoPlants", selected), Is.Null);
                e.DeleteEntity(produceUid);
            }
        });
        await pair.CleanReturnAsync();
    }

}
