using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Nutrition.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Botany;

// A connected player follows the starter hydroponics loop. Fixtures represent
// a pre-filled shuttle tray, breathable air and a powered extractor, rather
// than granting plant age, health, mutations, extra seeds, or harvested products.
[TestFixture]
public sealed class BotanyStarterPlayerPlaythroughTests : InteractionTest
{
    [Test]
    public async Task StarterSeedGrowsNaturallyHarvestsTwiceAndReplantsRealOffspring()
    {
        var tray = await SpawnTarget("hydroponicsTray");
        await Server.WaitAssertion(() =>
        {
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            var soil = SEntMan.GetComponent<PlantTrayComponent>(ToServer(tray));
            Assert.That(soil.WaterLevel, Is.EqualTo(100));
            Assert.That(soil.NutritionLevel, Is.EqualTo(100));
        });
        await InteractUsing("TomatoSeeds");
        NetEntity plant = default;
        await Server.WaitAssertion(() =>
        {
            var soil = SEntMan.GetComponent<PlantTrayComponent>(ToServer(tray));
            Assert.That(soil.PlantEntity, Is.Not.Null, "A normal seed packet must plant through ordinary interaction.");
            plant = SEntMan.GetNetEntity(soil.PlantEntity!.Value);
            Assert.That(SEntMan.GetComponent<PlantHolderComponent>(ToServer(plant)).Age, Is.LessThanOrEqualTo(2));
        });
        var start = STiming.CurTime;
        await WaitForHarvest(plant, start, 480);
        var firstAt = (STiming.CurTime - start).TotalSeconds;
        Target = plant;
        await PressKey(EngineKeyFunctions.Use);
        await RunTicks(5);
        NetEntity fruit = default;
        await Server.WaitAssertion(() =>
        {
            var fruits = SEntMan.EntityQuery<ProduceComponent>().Where(p => p.PlantProtoId?.Id == "TomatoPlants").ToArray();
            Assert.That(fruits, Has.Length.EqualTo(2));
            fruit = SEntMan.GetNetEntity(fruits[0].Owner);
            Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(fruits[0].Owner, fruits[0].TargetSolution, out _, out var solution), Is.True);
            Assert.That(solution!.Volume.Float(), Is.Positive);
            Assert.That(SEntMan.GetComponent<PlantHolderComponent>(ToServer(plant)).ReadyForHarvest, Is.False);
        });
        await WaitForHarvest(plant, STiming.CurTime, 360);
        var secondAt = (STiming.CurTime - start).TotalSeconds;
        Target = plant;
        await PressKey(EngineKeyFunctions.Use);
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            var count = SEntMan.EntityQuery<ProduceComponent>().Count(p => p.PlantProtoId?.Id == "TomatoPlants");
            Assert.That(count, Is.EqualTo(4));
            var soil = SEntMan.GetComponent<PlantTrayComponent>(ToServer(tray));
            var plantState = SEntMan.GetComponent<PlantHolderComponent>(ToServer(plant));
            TestContext.Progress.WriteLine($"Starter crop: first ready {firstAt:F1}s, second ready {secondAt:F1}s, 4 produce; soil water={soil.WaterLevel:F1} nutrition={soil.NutritionLevel:F1} weeds={soil.WeedLevel:F1} plant health={plantState.Health:F1}.");
        });
        // A powered extractor is normal starting equipment on a botanical shuttle.
        var extractor = await SpawnTarget("SeedExtractor");
        await Server.WaitPost(() =>
        {
            var receiver = SEntMan.GetComponent<ApcPowerReceiverComponent>(ToServer(extractor));
            receiver.NeedsPower = false;
            receiver.Powered = true;
        });
        await Pickup(fruit);
        await Interact();
        await RunTicks(5);
        NetEntity offspring = default;
        await Server.WaitAssertion(() =>
        {
            var seeds = SEntMan.EntityQuery<SeedComponent>().Where(s => s.PlantProtoId.Id == "TomatoPlants").ToArray();
            Assert.That(seeds, Is.Not.Empty);
            Assert.That(SEntMan.EntityQuery<ProduceComponent>().Count(p => p.PlantProtoId?.Id == "TomatoPlants"), Is.EqualTo(3));
            offspring = SEntMan.GetNetEntity(seeds[0].Owner);
            TestContext.Progress.WriteLine($"One real harvested fruit returned {seeds.Length} descendant seed packets; 3 fruit remain.");
        });
        var nextTray = await SpawnTarget("hydroponicsTray");
        await Pickup(offspring);
        await Interact();
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            var soil = SEntMan.GetComponent<PlantTrayComponent>(ToServer(nextTray));
            Assert.That(soil.PlantEntity, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(soil.PlantEntity!.Value).EntityPrototype!.ID, Is.EqualTo("TomatoPlants"));
        });
        // Use the rest of the same real harvest, without a second long fixture or
        // manufactured chemistry. The bun and knife are ordinary kitchen supplies.
        await CompleteBurgerFromHarvest();
    }

    private async Task CompleteBurgerFromHarvest()
    {
        NetEntity tomato = default;
        EntityUid tomatoUid = default;
        EntityUid bunUid = default;
        Solution originalTomato = default!;
        Solution originalBun = default!;
        Solution originalBottom = default!;
        Solution originalTop = default!;

        // ReagentId's hashing currently includes the Data list's identity, while
        // Equals compares its contents. Use Solution's native equality-aware
        // accumulation, not a hash dictionary that would count two ordinary
        // Nutriment entries separately (one per ingredient).
        Solution ReadFood(EntityUid source)
        {
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(source, "food", out _, out var food), Is.True);
            Assert.That(food!.Volume.Value, Is.Positive);
            return food.Clone();
        }

        static Solution Combine(params Solution[] ingredients)
        {
            var combined = new Solution();
            foreach (var food in ingredients)
            {
                foreach (var (id, amount) in food.Contents)
                    combined.AddReagent(id, amount);
                combined.MaxVolume += food.MaxVolume;
            }
            return combined;
        }

        static void AssertComposition(string stage, Solution expected, Solution actual)
        {
            static string Describe(Solution food) => string.Join(", ", food.Contents.Select(r =>
                $"{r.Reagent.Prototype}:{r.Quantity} (data {r.Reagent.Data?.Count ?? -1})"));
            TestContext.Progress.WriteLine($"{stage}: paid [{Describe(expected)}], obtained [{Describe(actual)}]; capacity paid {expected.MaxVolume}, obtained {actual.MaxVolume}.");
            foreach (var (id, amount) in expected.Contents)
                Assert.That(actual.GetReagentQuantity(id), Is.EqualTo(amount), $"{stage}: lost/duplicated {id}.");
            Assert.That(actual.Contents, Has.Count.EqualTo(expected.Contents.Count), $"{stage}: unexpected reagent.");
            Assert.That(actual.Volume, Is.EqualTo(expected.Volume), $"{stage}: paid volume changed.");
            Assert.That(actual.MaxVolume, Is.EqualTo(expected.MaxVolume), $"{stage}: new injectable room created or paid room lost.");
        }

        await Server.WaitAssertion(() =>
        {
            var fruit = SEntMan.EntityQuery<ProduceComponent>().First(p => p.PlantProtoId?.Id == "TomatoPlants");
            tomatoUid = fruit.Owner;
            tomato = SEntMan.GetNetEntity(tomatoUid);
            originalTomato = ReadFood(tomatoUid);
            Assert.That(SEntMan.System<FoodFreshnessSystem>().CanUseIngredient(tomatoUid), Is.True);
            Assert.That(Hands.ActiveHandEntity, Is.Null);
        });
        var bun = await SpawnTarget("FoodBreadBun");
        await Server.WaitAssertion(() =>
        {
            bunUid = ToServer(bun);
            originalBun = ReadFood(bunUid);
        });

        var knife = await SpawnTarget("KitchenKnife");
        await ClientUse(knife);
        await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.EqualTo(ToServer(knife))));
        var cuttingStarted = STiming.CurTime;
        await ClientUse(bun);
        Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1), "Cutting with a normal knife must start its real do-after.");
        await AwaitDoAfters();
        Assert.That((STiming.CurTime - cuttingStarted).TotalSeconds, Is.GreaterThanOrEqualTo(1));
        NetEntity bottom = default;
        NetEntity top = default;
        EntityUid bottomUid = default;
        EntityUid topUid = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(bunUid) && !SEntMan.IsQueuedForDeletion(bunUid), Is.False);
            bottomUid = SEntMan.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "FoodBreadBunBottom").Owner;
            topUid = SEntMan.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "FoodBreadBunTop").Owner;
            bottom = SEntMan.GetNetEntity(bottomUid);
            top = SEntMan.GetNetEntity(topUid);
            originalBottom = ReadFood(bottomUid);
            originalTop = ReadFood(topUid);
            AssertComposition("Knife cut", originalBun, Combine(originalBottom, originalTop));
        });
        // Use the same input bindings as a player. No teleporting the ingredient
        // into a hand, direct FoodSequence calls, or instantaneous do-after tags.
        Target = bottom;
        await PressKey(ContentKeyFunctions.Drop);
        await RunTicks(5);
        await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.Null));
        await ClientUse(tomato);
        await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.EqualTo(tomatoUid)));
        await ClientUse(bottom);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(tomatoUid) && !SEntMan.IsQueuedForDeletion(tomatoUid), Is.False);
            var sequence = SEntMan.GetComponent<FoodSequenceStartPointComponent>(bottomUid);
            Assert.That(sequence.FoodLayers, Has.Count.EqualTo(1));
            Assert.That(sequence.Finished, Is.False);
            AssertComposition("First layer", Combine(originalBottom, originalTomato), ReadFood(bottomUid));
        });
        await ClientUse(top);
        await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.EqualTo(topUid)));
        await ClientUse(bottom);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(topUid) && !SEntMan.IsQueuedForDeletion(topUid), Is.False);
            var sequence = SEntMan.GetComponent<FoodSequenceStartPointComponent>(bottomUid);
            Assert.That(sequence.FoodLayers, Has.Count.EqualTo(2));
            Assert.That(sequence.Finished, Is.True);
            Assert.That(SEntMan.EntityQuery<ProduceComponent>().Count(p => p.PlantProtoId?.Id == "TomatoPlants"), Is.EqualTo(2));
            var actual = ReadFood(bottomUid);
            AssertComposition("Finished burger", Combine(originalBun, originalTomato), actual);
            Assert.That(SEntMan.System<FoodFreshnessSystem>().TryReadRemaining(bottomUid, out var freshness), Is.True);
            Assert.That(freshness.TotalMinutes, Is.InRange(119d, 120d));
            TestContext.Progress.WriteLine($"Real player cooked the naturally harvested tomato into a finished burger: {actual.Volume} u, capacity {actual.MaxVolume} u, freshness {freshness.TotalMinutes:F2} min; 2 harvested tomatoes remain.");
        });
    }

    private async Task ClientUse(NetEntity target)
    {
        NetCoordinates coordinates = default;
        await Server.WaitAssertion(() =>
        {
            var transform = SEntMan.GetComponent<TransformComponent>(ToServer(target));
            coordinates = SEntMan.GetNetCoordinates(transform.Coordinates);
        });
        Target = target;
        await PressKey(EngineKeyFunctions.Use, coordinates: coordinates, cursorEntity: target);
        await RunTicks(5);
    }

    private async Task WaitForHarvest(NetEntity plant, TimeSpan start, int limit)
    {
        while ((STiming.CurTime - start).TotalSeconds < limit)
        {
            bool ready = false;
            await Server.WaitAssertion(() =>
            {
                var holder = SEntMan.GetComponent<PlantHolderComponent>(ToServer(plant));
                Assert.That(holder.Health, Is.Positive, "Starter crop died before harvest.");
                ready = holder.ReadyForHarvest;
            });
            if (ready)
                return;
            await RunSeconds(15);
        }
        Assert.Fail($"Normal crop did not become ready in {limit}s of actual growth ticks.");
    }
}
