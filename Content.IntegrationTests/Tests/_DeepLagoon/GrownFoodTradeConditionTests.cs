using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Server._DeepLagoon.Economy;
using Content.Server.Database;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class GrownFoodTradeConditionTests
{
    [Test]
    public async Task AuthenticHarvestMeetsOrdinaryTradeConditionButLossCannotBeRefilled()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var trade = e.System<PlayerTradeSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var original = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var stock = e.SpawnEntity("FoodTomato", map.GridCoords);
            botany.SpawnGrownProduct(original, "TomatoPlants", "FoodTomato", map.GridCoords, Vector2.Zero);
            var produce = e.EntityQuery<ProduceComponent>().Single(p =>
                p.PlantProtoId?.Id == "TomatoPlants" && p.PlantData != null);
            var fruit = produce.Owner;

            // Exercise the real preview and the same exact database predicate
            // that an ordinary minimum-100-condition buy order uses.
            var describe = typeof(PlayerTradeSystem).GetMethod("Describe", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var matches = typeof(EconomyOperations).GetMethod("Matches", BindingFlags.Static | BindingFlags.NonPublic)!;
            var order = new TradeOffer { Prototype = "FoodTomato", Criteria = new TradeCriteria() };
            TradeItem Read(EntityUid item) => (TradeItem)describe.Invoke(trade, [item])!;
            bool Fits(TradeItem item) => (bool)matches.Invoke(null, [order, item])!;

            Assert.That(solutions.TryGetSolution(stock, "food", out var originalStock, out var stockSolution), Is.True);
            Assert.That(solutions.TryGetSolution(fruit, "food", out var harvested, out var fruitSolution), Is.True);
            Assert.That(fruitSolution!.GetTotalPrototypeQuantity("Nutriment", "Vitamin"),
                Is.LessThan(stockSolution!.GetTotalPrototypeQuantity("Nutriment", "Vitamin")));
            Assert.That(Read(stock).Condition, Is.EqualTo(100));
            Assert.That(Fits(Read(stock)), Is.True);
            Assert.That(Read(fruit).Condition, Is.EqualTo(100));
            Assert.That(Fits(Read(fruit)), Is.True);

            // Freshness and the authenticated baseline also survive the actual
            // market snapshot load. Removing the recorded marker emulates an old
            // saved fruit: it must still use the legacy stock-relative condition.
            var capture = typeof(PlayerTradeSystem).GetMethod("Capture", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var bundle = typeof(PlayerTradeSystem).GetMethod("Bundle", BindingFlags.Instance | BindingFlags.NonPublic)!;
            TradeItem Capture() => (TradeItem)capture.Invoke(trade, [fruit, (EntityUid[])bundle.Invoke(trade, [fruit])!, null])!;
            var freshSaved = Capture();
            Assert.That(e.System<MapLoaderSystem>().TryLoadEntity(new StringReader(freshSaved.Snapshot),
                "fresh botany trade condition roundtrip", out var freshLoaded), Is.True);
            Assert.That(freshLoaded, Is.Not.Null);
            Assert.That(Read(freshLoaded!.Value.Owner).Condition, Is.EqualTo(100));
            e.RemoveComponent<HarvestedProduceTradeQualityComponent>(freshLoaded.Value.Owner);
            Assert.That(Read(freshLoaded.Value.Owner).Condition, Is.LessThan(100));
            Assert.That(Fits(Read(freshLoaded.Value.Owner)), Is.False);

            // An unrelated reagent may not make an incomplete fruit count as full.
            // Replaying the grown event or refilling the original nutrients cannot
            // create a fresh baseline or forget a real previously observed loss.
            var loss = FixedPoint2.New(1);
            Assert.That(solutions.RemoveReagent(harvested!.Value, "Nutriment", loss), Is.True);
            var damaged = Read(fruit).Condition;
            Assert.That(damaged, Is.LessThan(100).And.GreaterThan(0));
            Assert.That(Fits(Read(fruit)), Is.False);
            var grown = new ProduceGrownEvent();
            e.EventBus.RaiseLocalEvent(fruit, ref grown);
            Assert.That(Read(fruit).Condition, Is.EqualTo(damaged));
            Assert.That(solutions.TryAddReagent(harvested.Value, "Vitamin", loss), Is.True);
            Assert.That(Read(fruit).Condition, Is.EqualTo(damaged));
            Assert.That(solutions.TryAddReagent(harvested.Value, "Nutriment", loss), Is.True);
            Assert.That(Read(fruit).Condition, Is.EqualTo(damaged));
            Assert.That(Fits(Read(fruit)), Is.False);

            // The one-time condition record is a property of the fruit, never
            // genetics. It must survive the existing market serialization path.
            var seed = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(original),
                "TomatoPlants", produce.PlantData, map.GridCoords, user);
            Assert.That(e.HasComponent<HarvestedProduceTradeQualityComponent>(seed), Is.False);
            var packet = e.GetComponent<SeedComponent>(seed);
            Assert.That(e.HasComponent<HarvestedProduceTradeQualityComponent>(packet.PlantData!.Value), Is.False);

            var saved = Capture();
            Assert.That(saved.Condition, Is.EqualTo(damaged));
            Assert.That(e.System<MapLoaderSystem>().TryLoadEntity(new StringReader(saved.Snapshot),
                "botany trade condition roundtrip", out var loaded), Is.True);
            Assert.That(loaded, Is.Not.Null);
            Assert.That(Read(loaded!.Value.Owner).Condition, Is.EqualTo(damaged));

            // A raw fruit with no remaining freshness cannot fulfill the pristine order.
            var timer = e.GetComponent<FoodFreshnessTimerComponent>(fruit);
            timer.Remaining = TimeSpan.Zero;
            Assert.That(Read(fruit).Condition, Is.Zero);
            Assert.That(Fits(Read(fruit)), Is.False);

            // Legacy/store stock keeps its established nutritional criterion.
            Assert.That(solutions.RemoveReagent(originalStock!.Value, "Nutriment", loss), Is.True);
            Assert.That(Read(stock).Condition, Is.EqualTo(90));
            Assert.That(Fits(Read(stock)), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
