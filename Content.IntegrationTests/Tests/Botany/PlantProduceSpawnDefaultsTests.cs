using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantProduceSpawnDefaultsTests
{
    [TestCase("DLBumanPlants", "DLFoodBuman")]
    [TestCase("DLThermoaloePlants", "DLThermoaloeLeaf")]
    [TestCase("DLHyperzineCoffeePlants", "DLFoodHyperzineCoffee")]
    public async Task DirectSpawnHasFixedStockAndHarvestReplacesItWithActualGenetics(string species, string product)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var botany = e.System<BotanySystem>();
            var defaults = product switch
            {
                "DLFoodBuman" => new Dictionary<string, int> { ["DLBumanin"] = 105, ["BananaHonk"] = 105 },
                "DLThermoaloeLeaf" => new Dictionary<string, int> { ["DLBotanicalThermogel"] = 300 },
                _ => new Dictionary<string, int> { ["Nutriment"] = 200, ["Theobromine"] = 100, ["Stimulants"] = 60 },
            };

            var direct = e.SpawnAttachedTo(product, map.GridCoords);
            var directData = e.GetComponent<ProduceComponent>(direct);
            Assert.That(directData.PlantProtoId?.Id, Is.EqualTo(species));
            Assert.That(directData.PlantData, Is.Null, "Stock fruit must not acquire a grown genetics snapshot.");
            Assert.That(e.HasComponent<GrownHarvestProductComponent>(direct), Is.False);
            Assert.That(solutions.TryGetSolution(direct, directData.TargetSolution, out _, out var directSolution), Is.True);
            AssertComposition(directSolution!, defaults);
            var expectedCapacity = directSolution!.MaxVolume;
            Assert.That(directSolution.CanReact, Is.EqualTo(product != "DLFoodBuman"));

            // Real prototype/genes, deliberately non-default potency. The normal
            // harvest entry point must replace (not add to) the spawn defaults.
            var plant = e.SpawnAttachedTo(species, map.GridCoords);
            e.System<PlantSystem>().AdjustPotency(plant, 40);
            var genes = e.GetComponent<PlantComponent>(plant);
            var recipe = e.GetComponent<PlantChemicalsComponent>(plant).Chemicals;
            var expected = new Dictionary<string, int>();
            foreach (var (id, quantity) in recipe)
            {
                Assert.That(PlantProduceChemistry.TryGetNativeAmount(quantity, genes.Potency, out var amount), Is.True);
                if (amount > FixedPoint2.Zero)
                    expected.Add(id.Id, amount.Value);
            }

            // Assert the ordinary, species-only chemistry is still native to these recipes.
            var locked = product == "DLFoodBuman" ? new[] { "DLBumanin", "BananaHonk" }
                : product == "DLThermoaloeLeaf" ? new[] { "DLBotanicalThermogel" } : new[] { "Stimulants" };
            foreach (var id in locked)
                Assert.That(recipe[id].SpeciesOnly?.Id, Is.EqualTo(species));

            botany.SpawnGrownProduct(plant, species, product, map.GridCoords, Vector2.Zero);
            var (grownUid, grown) = GrownProduce(e, species).Single();
            Assert.That(e.HasComponent<GrownHarvestProductComponent>(grownUid), Is.True);
            Assert.That(solutions.TryGetSolution(grownUid, grown.TargetSolution, out _, out var harvested), Is.True);
            AssertComposition(harvested!, expected);
            Assert.That(harvested!.MaxVolume, Is.EqualTo(expectedCapacity + FixedPoint2.FromCents(expected.Values.Sum())));
            Assert.That(harvested.CanReact, Is.EqualTo(product != "DLFoodBuman"));
            AssertComposition(directSolution, defaults);

            // Grown seed/swab genetics still have the same species bindings.
            // No test transfers the two Buman reagents into a reactive solution.
            var snapshot = grown.PlantData!.Value;
            var harvestedGenes = e.GetComponent<PlantChemicalsComponent>(snapshot).Chemicals;
            Assert.That(harvestedGenes, Is.EquivalentTo(recipe));
            var unrelated = e.SpawnAttachedTo("TomatoPlants", map.GridCoords);
            var target = e.GetComponent<PlantChemicalsComponent>(unrelated).Chemicals;
            for (var i = 0; i < 16; i++)
            {
                var cross = new PlantCrossPollinateEvent(snapshot, new EntProtoId(species));
                e.EventBus.RaiseLocalEvent(unrelated, ref cross);
                foreach (var id in locked)
                    Assert.That(target.ContainsKey(id), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("BloodTomatoPlants", "FoodBloodTomato", true)]
    [TestCase("DLPoisonDeathNettlePlants", "DLPoisonDeathNettle", false)]
    public async Task DirectSpawnDoesNotRollVariantAndHarvestInheritsOnlyItsActualLine(string species, string product, bool blood)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var botany = e.System<BotanySystem>();
            var defaults = blood
                ? new Dictionary<string, int> { ["Blood"] = 1000, ["Vitamin"] = 400 }
                : new Dictionary<string, int>();
            for (var i = 0; i < 2; i++)
            {
                var direct = e.SpawnAttachedTo(product, map.GridCoords);
                var data = e.GetComponent<ProduceComponent>(direct);
                Assert.That(data.PlantData, Is.Null);
                Assert.That(e.HasComponent<GrownHarvestProductComponent>(direct), Is.False);
                Assert.That(solutions.TryGetSolution(direct, data.TargetSolution, out _, out var stock), Is.True);
                AssertComposition(stock!, defaults);
            }

            // A real plant lineage, with one bound random choice. Two fruit spawns
            // must not draw the variant again or combine it with stock Blood/acids.
            var plant = e.SpawnAttachedTo(species, map.GridCoords);
            var proto = new EntProtoId(species);
            e.System<PlantChemicalsSystem>().EnsureSpeciesVariant(plant, proto);
            var chemistry = e.GetComponent<PlantChemicalsComponent>(plant);
            var chosen = chemistry.SpeciesVariant;
            Assert.That(chosen, Is.Not.Null);
            var expected = new Dictionary<string, int>();
            var potency = e.GetComponent<PlantComponent>(plant).Potency;
            foreach (var (id, quantity) in chemistry.Chemicals)
            {
                Assert.That(PlantProduceChemistry.TryGetNativeAmount(quantity, potency, out var amount), Is.True);
                if (amount > FixedPoint2.Zero)
                    expected.Add(id.Id, amount.Value);
            }

            botany.SpawnGrownProduct(plant, proto, product, map.GridCoords, Vector2.Zero);
            botany.SpawnGrownProduct(plant, proto, product, map.GridCoords, Vector2.Zero);
            var grown = GrownProduce(e, species);
            Assert.That(grown.Count, Is.EqualTo(2));
            foreach (var (fruitUid, fruit) in grown)
            {
                var snapshot = e.GetComponent<PlantChemicalsComponent>(fruit.PlantData!.Value);
                Assert.That(snapshot.SpeciesVariant, Is.EqualTo(chosen));
                Assert.That(snapshot.Chemicals[chosen!].SpeciesOnly, Is.EqualTo(proto));
                Assert.That(solutions.TryGetSolution(fruitUid, fruit.TargetSolution, out _, out var actual), Is.True);
                AssertComposition(actual!, expected);
                foreach (var id in chemistry.VariantOptions.Keys)
                    Assert.That(actual!.GetTotalPrototypeQuantity(id.Id) > FixedPoint2.Zero,
                        Is.EqualTo(id.Id == chosen), $"Unexpected variant {id.Id}");
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestPrototypes]
    private const string DeterministicExtractor = @"
- type: entity
  id: StockVariantSiblingSeedExtractor
  parent: SeedExtractor
  components:
  - type: SeedExtractor
    baseSeeds:
      min: 2
      max: 2
";

    [TestCase("BloodTomatoPlants", "FoodBloodTomato", true)]
    [TestCase("DLPoisonDeathNettlePlants", "DLPoisonDeathNettle", true)]
    [TestCase("TomatoPlants", "FoodTomato", false)]
    public async Task ExtractingStockFruitCreatesOneLineageForSiblingSeeds(string species, string product, bool variant)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var extractor = e.SpawnAttachedTo("StockVariantSiblingSeedExtractor", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(extractor).Powered = true;
            var fruit = e.SpawnAttachedTo(product, map.GridCoords);
            var source = e.GetComponent<ProduceComponent>(fruit);
            Assert.That(source.PlantData, Is.Null);
            Assert.That(e.HasComponent<GrownHarvestProductComponent>(fruit), Is.False);

            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(fruit, source.TargetSolution, out _, out var stock), Is.True);
            var originalVolume = stock!.Volume;
            // Snapshot IDs, exact quantities and independent metadata. The native
            // ReagentQuantity.Equals currently uses != for the quantity comparison.
            var original = stock.Contents.Select(reagent => (reagent.Reagent.Prototype,
                reagent.Quantity, Data: reagent.Reagent.Data?.Select(data => data.Clone()).ToArray())).ToArray();
            var before = SeedPackets(e).Select(packet => packet.Uid).ToHashSet();
            var extraction = new InteractUsingEvent(user, fruit, extractor, map.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor, extraction);
            Assert.That(extraction.Handled, Is.True);
            Assert.That(e.IsQueuedForDeletion(fruit), Is.True);
            Assert.That(source.PlantData, Is.Null, "Extracting a stock fruit must not counterfeit grown produce.");
            Assert.That(stock.Volume, Is.EqualTo(originalVolume));
            Assert.That(stock.Contents.Count, Is.EqualTo(original.Length), "Do not add the rolled lineage's chemistry to the stock fruit.");
            for (var i = 0; i < original.Length; i++)
            {
                var expected = original[i];
                var actual = stock.Contents[i];
                Assert.That(actual.Reagent.Prototype, Is.EqualTo(expected.Prototype), $"Reagent {i} identity");
                Assert.That(actual.Quantity.Value, Is.EqualTo(expected.Quantity.Value), $"Reagent {i} exact amount");
                Assert.That(actual.Reagent.Data, Is.EqualTo(expected.Data), $"Reagent {i} metadata");
            }

            var packets = SeedPackets(e).Where(packet => !before.Contains(packet.Uid)).ToArray();
            Assert.That(packets, Has.Length.EqualTo(2));
            Assert.That(packets.Select(packet => packet.Seed.PlantProtoId.Id), Is.All.EqualTo(species));

            // Replay the physical fruit before deferred deletion: it cannot roll
            // again or create any additional seed packets.
            e.EventBus.RaiseLocalEvent(extractor, new InteractUsingEvent(user, fruit, extractor, map.GridCoords));
            Assert.That(SeedPackets(e).Count(packet => !before.Contains(packet.Uid)), Is.EqualTo(2));

            if (!variant)
            {
                // Ordinary stock fruit keeps the prototype-only packet path.
                Assert.That(packets.Select(packet => packet.Seed.PlantData), Is.All.Null);
                return;
            }

            Assert.That(packets.All(packet => packet.Seed.PlantData.HasValue), Is.True);
            var snapshots = packets.Select(packet => packet.Seed.PlantData!.Value).ToArray();
            Assert.That(snapshots.Distinct().Count(), Is.EqualTo(2), "Sibling packets own distinct snapshots.");
            var first = e.GetComponent<PlantChemicalsComponent>(snapshots[0]);
            var second = e.GetComponent<PlantChemicalsComponent>(snapshots[1]);
            var chosen = first.SpeciesVariant;
            Assert.That(chosen, Is.Not.Null);
            Assert.That(second.SpeciesVariant, Is.EqualTo(chosen));
            Assert.That(second.Chemicals, Is.EquivalentTo(first.Chemicals));
            Assert.That(second.Chemicals, Is.Not.SameAs(first.Chemicals));
            // The candidate pool lives on the species template. Read its keys
            // once; inspect the independent set, not restricted component methods.
            Assert.That(e.System<BotanySystem>().TryGetPlantComponent<PlantChemicalsComponent>(null,
                new EntProtoId(species), out var template), Is.True);
            var pool = template!.VariantOptions.Keys.ToHashSet();
            Assert.That(first.Chemicals.Where(entry => pool.Contains(entry.Key)).Select(entry => entry.Key.Id),
                Is.EqualTo(new[] { chosen }));
            Assert.That(first.Chemicals[chosen!].SpeciesOnly?.Id, Is.EqualTo(species));

            foreach (var (uid, seed) in packets)
            {
                Assert.That(e.GetComponent<TransformComponent>(seed.PlantData!.Value).ParentUid, Is.EqualTo(uid));
                var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
                var plant = new PlantingSeedAttemptEvent((uid, seed), user);
                e.EventBus.RaiseLocalEvent(tray, ref plant);
                Assert.That(e.IsQueuedForDeletion(uid), Is.True);
                var child = e.GetComponent<PlantTrayComponent>(tray).PlantEntity;
                Assert.That(child, Is.Not.Null);
                var inherited = e.GetComponent<PlantChemicalsComponent>(child!.Value);
                Assert.That(inherited.SpeciesVariant, Is.EqualTo(chosen));
                Assert.That(inherited.Chemicals, Is.EquivalentTo(first.Chemicals));

                // Reusing a spent packet must neither reroll nor yield another plant.
                var replayTray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
                var replay = new PlantingSeedAttemptEvent((uid, seed), user);
                e.EventBus.RaiseLocalEvent(replayTray, ref replay);
                Assert.That(e.GetComponent<PlantTrayComponent>(replayTray).PlantEntity, Is.Null);
            }
        });
        await pair.CleanReturnAsync();
    }

    private static List<(EntityUid Uid, SeedComponent Seed)> SeedPackets(IEntityManager entities)
    {
        var packets = new List<(EntityUid, SeedComponent)>();
        var query = entities.EntityQueryEnumerator<SeedComponent>();
        while (query.MoveNext(out var uid, out var seed))
            packets.Add((uid, seed));

        return packets;
    }

    private static List<(EntityUid Uid, ProduceComponent Produce)> GrownProduce(IEntityManager entities, string species)
    {
        var grown = new List<(EntityUid, ProduceComponent)>();
        var query = entities.EntityQueryEnumerator<ProduceComponent>();
        while (query.MoveNext(out var uid, out var produce))
        {
            if (produce.PlantProtoId?.Id == species && produce.PlantData.HasValue)
                grown.Add((uid, produce));
        }

        return grown;
    }

    private static void AssertComposition(Solution solution, IReadOnlyDictionary<string, int> expected)
    {
        Assert.That(solution.Contents.Count, Is.EqualTo(expected.Count));
        foreach (var (id, cents) in expected)
            Assert.That(solution.GetTotalPrototypeQuantity(id), Is.EqualTo(FixedPoint2.FromCents(cents)), id);
        Assert.That(solution.Volume, Is.EqualTo(FixedPoint2.FromCents(expected.Values.Sum())));
    }
}
