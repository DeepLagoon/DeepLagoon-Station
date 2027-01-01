#nullable enable annotations

using System;
using System.Linq;
using System.Reflection;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Systems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorAnalyzerPhenotypeTests
{
    [TestPrototypes]
    private const string DeterministicExtractor = @"
- type: entity
  id: SelectorAnalyzerPhenotypeExtractor
  parent: SeedExtractor
  components:
  - type: SeedExtractor
    baseSeeds:
      min: 2
      max: 2
";

    [Test]
    public async Task DisplayMatchesRealSelectorAndReproductionWithoutChangingGenes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            var botany = e.System<BotanySystem>();
            var plants = e.System<PlantSystem>();
            GenomeMap? selected = null;
            GenomeNode[] learned = [];
            // Actual round map only. Select connected root neighbours, avoiding conditional
            // traits, seedlessness and species change. Prefer potency+yield+chemistry.
            foreach (var species in new[] { "AmbrosiaDeusPlants", "AmbrosiaVulgarisPlants", "AloePlants",
                         "PoppyPlants", "TomatoPlants", "PotatoPlants", "CarrotPlants", "BananaPlants",
                         "ApplePlants", "WheatPlants", "CornPlants", "OrangePlants", "CherryPlants" })
            {
                if (!maps.TryGetMap(species, out var map) ||
                    !botany.TryGetPlantComponent<PlantChemicalsComponent>(null, species, out var recipe) ||
                    recipe.Chemicals.Keys.All(id => id.Id is "Nutriment" or "Vitamin" or "Protein"))
                    continue;
                var candidates = map.Nodes.Where(n => n.Position.Ring == 1 &&
                    n.PropertyId is "pot" or "yield" or "chem").GroupBy(n => n.PropertyId).Select(g => g.First()).ToArray();
                if (!candidates.Any(n => n.PropertyId == "pot") || candidates.Length <= learned.Length)
                    continue;
                selected = map;
                learned = candidates;
            }
            Assume.That(selected, Is.Not.Null, "A potency-sensitive fixture needs a connected potency node in this random round.");
            var actualMap = selected!;
            var user = e.SpawnEntity("MobHuman", testMap.GridCoords);
            var donorTray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            var donor = e.SpawnEntity(actualMap.SpeciesId, testMap.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(donorTray, donor);
            var genes = e.GetComponent<PlantComponent>(donor);
            plants.AdjustYield(donor, 3 - genes.Yield);
            plants.AdjustPotency(donor, 10 - genes.Potency);
            var state = e.System<PlantSelectorStateSystem>().BindToMap(donor, actualMap.RoundSeed, actualMap.SpeciesId);
            state.OwnedNodes.UnionWith(learned.Select(n => n.Id));
            var holder = e.GetComponent<PlantHolderComponent>(donor);
            holder.NextUpdate = TimeSpan.MaxValue;
            holder.Age = 4;
            holder.YieldMod = 1;
            var effective = e.System<PlantSelectorEffectiveStatsSystem>();
            Assert.That(effective.TryGetStats(donor, actualMap.SpeciesId, out var stats), Is.True);
            Assert.That(stats.AppliedSelectorState, Is.True);
            Assert.That(stats.Potency, Is.EqualTo(15));
            Assert.That(stats.Yield, Is.EqualTo(3 + learned.Count(n => n.PropertyId == "yield")));

            // Exercise the real read model used by the UI, not a second hand-written formula.
            var analyzer = e.System<PlantAnalyzerSystem>();
            var build = typeof(PlantAnalyzerSystem).GetMethod("BuildAnalyzerState", BindingFlags.NonPublic | BindingFlags.Instance)!;
            BotanyAnalyzerState Read(EntityUid target, EntityUid? genotype) =>
                (BotanyAnalyzerState)build.Invoke(analyzer, [target, genotype, new EntProtoId(actualMap.SpeciesId), null])!;
            void AssertPhenotype(BotanyAnalyzerState scan)
            {
                Assert.That(scan.Traits?.Yield, Is.EqualTo(stats.Yield));
                Assert.That(scan.Traits?.Potency, Is.EqualTo(stats.Potency));
                Assert.That(scan.Traits?.Maturation, Is.EqualTo(stats.Maturation));
            }
            var profile = Read(donor, donor);
            AssertPhenotype(profile);
            Assert.That(profile.HasComposition, Is.True);
            Assert.That(profile.Growth?.Stage, Is.EqualTo(plants.GetGrowthStageValue(donor, operational: true)));
            Assert.That(genes.Yield, Is.EqualTo(3));
            Assert.That(genes.Potency, Is.EqualTo(10));

            // Real native batch -> grown fruit. The displayed predicted chemistry must match
            // its actual physical solution for these non-conditional selected properties.
            holder.Age = (int)Math.Ceiling(stats.Maturation + stats.Production + 1);
            holder.ReadyForHarvest = true;
            e.System<PlantHarvestSystem>().DoHarvest(donor, donor);
            var fruit = e.EntityQuery<ProduceComponent>().First(f => f.PlantProtoId?.Id == actualMap.SpeciesId && f.PlantData != null);
            var fruitGenetics = fruit.PlantData!.Value;
            var fruitProfile = Read(fruit.Owner, fruitGenetics);
            AssertPhenotype(fruitProfile);
            Assert.That(fruitProfile.IsProduce, Is.True);
            Assert.That(fruitProfile.Chemicals, Is.EquivalentTo(profile.Chemicals));
            var fruitState = e.GetComponent<PlantSelectorStateComponent>(fruitGenetics);
            Assert.That(fruitState.OwnedNodes, Is.EquivalentTo(state.OwnedNodes));
            Assert.That(fruitState.OwnedNodes, Is.Not.SameAs(state.OwnedNodes));
            Assert.That(e.GetComponent<PlantComponent>(fruitGenetics).Potency, Is.EqualTo(10));

            // Real extractor interaction -> real packet -> native planting event. No inheritance
            // calls or state injection on the descendant, so a missing copy at any hop fails here.
            var extractor = e.SpawnEntity("SelectorAnalyzerPhenotypeExtractor", testMap.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(extractor).Powered = true;
            var extract = new InteractUsingEvent(user, fruit.Owner, extractor, testMap.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor, extract);
            Assert.That(extract.Handled, Is.True);
            var packet = e.EntityQuery<SeedComponent>().First(s => s.PlantProtoId.Id == actualMap.SpeciesId && s.PlantData != null);
            var packetGenetics = packet.PlantData!.Value;
            AssertPhenotype(Read(packet.Owner, packetGenetics));
            var packetState = e.GetComponent<PlantSelectorStateComponent>(packetGenetics);
            Assert.That(packetState.OwnedNodes, Is.EquivalentTo(fruitState.OwnedNodes));
            Assert.That(packetState.OwnedNodes, Is.Not.SameAs(fruitState.OwnedNodes));
            var childTray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            var plantEvent = new PlantingSeedAttemptEvent((packet.Owner, packet), user);
            e.EventBus.RaiseLocalEvent(childTray, ref plantEvent);
            var child = e.GetComponent<PlantTrayComponent>(childTray).PlantEntity!.Value;
            var childState = e.GetComponent<PlantSelectorStateComponent>(child);
            Assert.That(childState.OwnedNodes, Is.EquivalentTo(packetState.OwnedNodes));
            Assert.That(childState.OwnedNodes, Is.Not.SameAs(packetState.OwnedNodes));
            Assert.That(childState.RoundSeed, Is.EqualTo(actualMap.RoundSeed));
            Assert.That(effective.TryGetStats(child, actualMap.SpeciesId, out var childStats), Is.True);
            Assert.That(childStats, Is.EqualTo(stats));
            AssertPhenotype(Read(child, child));
            Assert.That(e.GetComponent<PlantComponent>(child).Yield, Is.EqualTo(3));
            Assert.That(e.GetComponent<PlantComponent>(child).Potency, Is.EqualTo(10));
            var ordinaryCopy = botany.ClonePlantSnapshotData(child, inheritSelectorState: false)!.Value;
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(ordinaryCopy), Is.False);
            Assert.That(e.GetComponent<PlantComponent>(ordinaryCopy).Potency, Is.EqualTo(10));
            botany.DeletePlantSnapshot(ordinaryCopy);
        });
        await pair.CleanReturnAsync();
    }
}
