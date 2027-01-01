#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.EntityEffects;
using Content.Shared.EntityEffects.Effects.Botany;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorChemicalStabilityTests
{
    private const string Species = "ChanterellePlants";

    [TestPrototypes]
    private const string LegacyTables = """
        - type: weightedRandomFillSolution
          id: SelectorStabilityExistingTest
          fills:
          - quantity: 10
            weight: 1
            reagents: [Nutriment]
        - type: weightedRandomFillSolution
          id: SelectorStabilityNewTest
          fills:
          - quantity: 10
            weight: 1
            reagents: [Ash]
        """;

    [TestCase(false, TestName = "StandardMutagenEffectsRespectStabilityOnlyForExistingAmounts")]
    [TestCase(true, TestName = "LegacyWeightedEffectsRetainStabilityCompatibility")]
    public async Task StabilityMatrix(bool legacy)
    {
        // The deterministic round and, for the standard route, single-choice waste table
        // belong only to this server. Never edit shared prototype objects or pooled RNG state.
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var grid = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            maps.BeginRound("stability-test-1");
            Assert.That(maps.TryGetMap(Species, out var map), Is.True);
            var stable = map!.Nodes.Single(n => n.PropertyId == "stable");
            var effects = e.System<SharedEntityEffectsSystem>();
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();

            PlantMutateChemicals adjust;
            PlantMutateChemicals add;
            if (legacy)
            {
                adjust = new PlantMutateChemicals { RandomChemTables = ["SelectorStabilityExistingTest"] };
                add = new PlantMutateChemicals { RandomChemTables = ["SelectorStabilityNewTest"] };
            }
            else
            {
                // Use the loaded effects from the standard table, rather than calling their
                // implementation directly. Only replace the waste choices on this throwaway server.
                var table = prototypes.Index<RandomPlantMutationListPrototype>("RandomPlantMutations");
                adjust = (PlantMutateChemicals) table.Mutations.Single(m => m.Name == "ChangeChemicalQuantity").Effect;
                add = (PlantMutateChemicals) table.Mutations.Single(m => m.Name == "AddWasteChemical").Effect;
                Assert.That(adjust.Mode, Is.EqualTo(PlantChemistryMutationMode.AdjustExisting));
                Assert.That(add.Mode, Is.EqualTo(PlantChemistryMutationMode.AddWaste));
                var waste = add.RandomChemTables.Single();
                var changed = new Dictionary<Type, HashSet<string>>();
                prototypes.LoadString($"""
                    - type: weightedRandomFillSolution
                      id: {waste.Id}
                      fills:
                      - quantity: 1
                        weight: 1
                        reagents: [Ash]
                    """, overwrite: true, changed: changed);
                prototypes.ReloadPrototypes(changed);
            }

            foreach (var round in new string?[] { null, map.RoundSeed, "stale-round" })
            {
                var plant = e.SpawnEntity(Species, grid.GridCoords);
                if (round != null)
                {
                    var state = e.EnsureComponent<PlantSelectorStateComponent>(plant);
                    state.RoundSeed = round;
                    state.SpeciesId = Species;
                    state.OwnedNodes.Add(stable.Id);
                }
                else
                {
                    Assert.That(e.HasComponent<PlantSelectorStateComponent>(plant), Is.False);
                }

                var chemicals = e.GetComponent<PlantChemicalsComponent>(plant).Chemicals;
                var original = chemicals.Single();
                Assert.That(original.Key.Id, Is.EqualTo("Nutriment"));
                Assert.That(original.Value.Inherent, Is.True);
                // The chanterelle's one reagent is inside all three adjustment ranges:
                // every random field/direction changes its quantity on an unprotected plant.
                Assert.That(effects.TryApplyEffect(plant, adjust), Is.True);
                var after = chemicals[original.Key];
                if (round == map.RoundSeed)
                    Assert.That(after, Is.EqualTo(original.Value), "Stable must not reroll, add, or adjust.");
                else
                    Assert.That((after.Min, after.Max, after.PotencyDivisor),
                        Is.Not.EqualTo((original.Value.Min, original.Value.Max, original.Value.PotencyDivisor)));
                Assert.That(chemicals.Count, Is.EqualTo(1));

                Assert.That(effects.TryApplyEffect(plant, add), Is.True);
                Assert.That(chemicals.Count, Is.EqualTo(2));
                Assert.That(chemicals["Ash"].Inherent, Is.False);
                Assert.That(chemicals[original.Key], Is.EqualTo(after));
                if (!legacy)
                {
                    var ash = chemicals["Ash"];
                    Assert.That(effects.TryApplyEffect(plant, add), Is.True);
                    Assert.That(chemicals.Count, Is.EqualTo(2));
                    Assert.That(chemicals["Ash"], Is.EqualTo(ash), "An exhausted waste pool must not adjust an existing reagent.");
                    Assert.That(chemicals[original.Key], Is.EqualTo(after));
                }
            }
        });
        await pair.CleanReturnAsync();
    }
}
