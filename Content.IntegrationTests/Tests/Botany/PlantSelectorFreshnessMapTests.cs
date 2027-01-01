using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorFreshnessMapTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: SelectorFreshnessMixedTestPlants
  parent: TomatoPlants
  components:
  - type: PlantData
    productPrototypes: [FoodTomato, SpaceCash]
";

    [Test]
    public async Task MapsExcludeWholeFreshnessEffectsForUnsupportedAndMixedNativeOutputs()
    {
        await using var pair = await PoolManager.GetServerClient();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            var botany = e.System<BotanySystem>();
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var factory = pair.Server.ResolveDependency<IComponentFactory>();
            var effects = EffectCatalog.All.Where(effect => effect.Terms.Any(t => t.Target == EffectTarget.FreshnessMinutes))
                .Select(effect => effect.Id).ToHashSet(StringComparer.Ordinal);
            Assert.That(effects, Is.EquivalentTo(new[] { "shelf", "fragile", "skin" }));
            string[] nonFresh = ["WheatPlants", "MeatWheatPlants", "OatPlants", "RicePlants", "SugarcanePlants", "TeaPlantPlants",
                "PapercanePlants", "TowercapPlants", "SteelcapPlants", "CannabisPlants", "RainbowCannabisPlants", "TobaccoPlants",
                "NettlePlants", "DeathNettlePlants", "SoybeanPlants", "KoibeanPlants", "BloonionPlants", "CottonPlants", "PyrottonPlants",
                "GlasstlePlants", "KillerTomatoPlants", "DeepLagoonSpesosPlant", "SelectorFreshnessMixedTestPlants"];
            string[] fresh = ["TomatoPlants", "EggyPlants", "DeepLagoonBeesPlant", "DeepLagoonAvocadoPlant", "DeepLagoonCoffeePlant"];
            foreach (var species in nonFresh)
            {
                Assert.That(maps.TryGetMap(species, out var map), Is.True, species);
                Assert.That(map!.Nodes.Any(node => node.PropertyId != null && effects.Contains(node.PropertyId)), Is.False, species);
                Assert.That(map.Nodes.Count(node => node.Kind == NodeKind.Minor), Is.EqualTo(22), species);
                Assert.That(map.Nodes.Count(node => node.Kind == NodeKind.Major), Is.EqualTo(10), species);
                Assert.That(map.Nodes.Count(node => node.Kind == NodeKind.Keystone), Is.EqualTo(8), species);
                Assert.That(GameGenomeAdapter.TryRead(botany, e, null, species, out var sample), Is.True, species);
                Assert.That(sample!.Stats.FreshnessMinutes, Is.Null, species);
            }
            foreach (var species in fresh)
            {
                Assert.That(GameGenomeAdapter.TryRead(botany, e, null, species, out var sample), Is.True, species);
                Assert.That(sample!.Stats.FreshnessMinutes, Is.EqualTo(120m), species);
            }
            Assert.That(prototypes.Index<EntityPrototype>("SelectorFreshnessMixedTestPlants")
                .TryComp<PlantDataComponent>(out var mixed, factory), Is.True);
            Assert.That(mixed!.ProductPrototypes.Count, Is.EqualTo(2));

            // Check every concrete native species against the same physical-output eligibility
            // and ensure the explicit marker never accidentally enables a nonfood generator pool.
            foreach (var plant in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
                if (plant.Abstract || !plant.TryComp<PlantDataComponent>(out var data, factory)) continue;
                var supported = data.ProductPrototypes.Count > 0 && data.ProductPrototypes.All(product =>
                    prototypes.TryIndex(product, out var p) && !p.Abstract && p.HasComp<FoodComponent>(factory) &&
                    SelectorFreshnessRules.IsSupportedRawPrototype(botany, product));
                Assert.That(maps.TryGetMap(plant.ID, out var map), Is.True, plant.ID);
                if (!supported)
                    Assert.That(map!.Nodes.All(node => node.PropertyId == null || !effects.Contains(node.PropertyId)), Is.True, plant.ID);

                // Recreate the ordinary graph using the native species targets and the
                // expected freshness eligibility, not the actual map's chosen effects.
                // All concrete Lagoon species also receive exactly the three configured
                // terminal unique leaves; they do not alter the ordinary graph.
                var transitions = data.MutationPrototypes.Where(target => target.Id != plant.ID &&
                        prototypes.TryIndex(target, out var p) && !p.Abstract && p.HasComp<PlantDataComponent>(factory))
                    .Select(target => new SpeciesTransition(plant.ID, target.Id));
                var original = GenomeMapGenerator.Generate(map!.RoundSeed, plant.ID, transitions,
                    EffectCatalog.GeneratorProperties.Where(property => supported || !effects.Contains(property.Id)));
                var expected = GenomeUniqueLeaves.AttachConfiguredLeaves(original,
                [
                    new("selfharvest", NodeKind.Unique),
                    new("sleep", NodeKind.Unique),
                    new("synthesis", NodeKind.Unique),
                ]);
                Assert.That(map.Nodes, Is.EqualTo(expected.Nodes), plant.ID);
                Assert.That(map.Edges, Is.EqualTo(expected.Edges), plant.ID);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task IndustrialRawOutputsStayUntrackedButActualHarvestedEggAndHoneycombBecomeFresh()
    {
        await using var pair = await PoolManager.GetServerClient();
        var coordinates = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var freshness = e.System<FoodFreshnessSystem>();
            string[] untracked = ["Log", "SteelLog", "Papercane", "WheatBushel", "Nettle", "DeathNettle", "CottonBol", "PyrottonBol",
                "FoodGlasstle", "FoodEgg", "FoodHoneyComb"];
            foreach (var prototype in untracked)
            {
                var item = e.SpawnEntity(prototype, coordinates.GridCoords);
                Assert.That(e.HasComponent<FoodFreshnessTimerComponent>(item), Is.False, prototype);
                Assert.That(freshness.TryReadRemaining(item, out _), Is.False, prototype);
            }
            var tomato = e.SpawnEntity("FoodTomato", coordinates.GridCoords);
            Assert.That(freshness.TryReadRemaining(tomato, out var ordinaryRemaining), Is.True);
            Assert.That(ordinaryRemaining, Is.EqualTo(TimeSpan.FromMinutes(120)));
            var trays = e.System<PlantTraySystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var user = e.SpawnEntity(null, coordinates.GridCoords);
            foreach (var species in new[] { "EggyPlants", "DeepLagoonBeesPlant" })
            {
                var tray = e.SpawnEntity("hydroponicsTray", coordinates.GridCoords);
                var plant = e.SpawnEntity(species, coordinates.GridCoords);
                trays.PlantingPlantInTray(tray, plant);
                var holder = e.GetComponent<PlantHolderComponent>(plant);
                holder.Age = 40;
                holder.ReadyForHarvest = true;
                harvest.DoHarvest(plant, user);
                var crops = e.EntityQuery<ProduceComponent>().Where(p => p.PlantProtoId?.Id == species).ToArray();
                Assert.That(crops, Is.Not.Empty, species);
                foreach (var crop in crops)
                {
                    Assert.That(crop.PlantData, Is.Not.Null, species);
                    Assert.That(freshness.TryReadRemaining(crop.Owner, out var remaining), Is.True, species);
                    Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(120)), species);
                }
            }
        });
        await pair.CleanReturnAsync();
    }
}
