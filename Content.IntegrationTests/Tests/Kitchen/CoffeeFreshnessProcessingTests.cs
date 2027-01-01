using System;
using System.Linq;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Storage.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class CoffeeFreshnessProcessingTests
{
    [TestCase("FoodCoffee", false, false)]
    [TestCase("FoodCoffee", true, false)]
    [TestCase("DLFoodHyperzineCoffee", false, false)]
    [TestCase("DLFoodHyperzineCoffee", true, false)]
    [TestCase("DLFoodHyperzineCoffee", false, true)]
    [TestCase("DLFoodHyperzineCoffee", true, true)]
    public async Task CoffeePeelingRejectsExpiredBerriesBeforeSweepButPreservesFreshDryBeans(string prototype, bool expired, bool human)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var berry = EntityUid.Invalid;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var freshness = e.System<FoodFreshnessSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            // Check ordinary MobHuman through real hands as well as a bodyless
            // fixture isolating the authoritative UseInHand peeling handler from
            // FoodSystem's independent eating check and event ordering.
            var user = e.SpawnAttachedTo(human ? "MobHuman" : null, map.GridCoords);
            berry = e.SpawnAttachedTo(prototype, map.GridCoords);
            var hands = e.System<SharedHandsSystem>();
            if (human)
                Assert.That(hands.TryPickupAnyHand(user, berry, animate: false), Is.True);
            var timer = e.GetComponent<FoodFreshnessTimerComponent>(berry);
            var peeling = e.GetComponent<SpawnItemsOnUseComponent>(berry);
            Assert.That(peeling.Uses, Is.EqualTo(1));
            Assert.That(solutions.TryGetSolution(berry, "food", out _, out var food), Is.True);
            var originalVolume = food!.Volume;

            if (expired)
                timer.LastSample -= timer.Remaining + TimeSpan.FromMilliseconds(10);
            Assert.That(freshness.CanUseIngredient(berry), Is.EqualTo(!expired));
            Assert.That(e.IsQueuedForDeletion(berry), Is.False,
                "The guard only settles freshness; the sweep owns conversion.");

            if (human)
            {
                Assert.That(hands.IsHolding(user, berry, out var hand), Is.True);
                Assert.That(hands.TryUseItemInHand(user, handName: hand!.Name), Is.True);
            }
            else
            {
                var use = new UseInHandEvent(user);
                e.EventBus.RaiseLocalEvent(berry, use);
                Assert.That(use.Handled, Is.True);
            }
            var beans = e.EntityQuery<MetaDataComponent>()
                .Where(m => m.EntityPrototype?.ID == "FoodCoffeeBeansRaw").ToArray();
            if (expired)
            {
                Assert.That(beans, Is.Empty);
                Assert.That(peeling.Uses, Is.EqualTo(1), "Rejection must not spend the peeling use.");
                Assert.That(food.Volume, Is.EqualTo(originalVolume));
                Assert.That(e.IsQueuedForDeletion(berry), Is.False,
                    "Only normal expiry conversion may remove the expired berry.");
            }
            else
            {
                Assert.That(beans, Has.Length.EqualTo(1));
                Assert.That(e.IsQueuedForDeletion(berry), Is.True);
                Assert.That(freshness.TryReadRemaining(beans.Single().Owner, out _), Is.False,
                    "Legitimate fresh peeling retains the native untracked dry-bean behavior.");
            }
        });

        if (expired)
        {
            await pair.RunTicksSync(120);
            await pair.Server.WaitAssertion(() =>
            {
                var e = pair.Server.EntMan;
                Assert.That(e.EntityExists(berry), Is.False);
                Assert.That(e.EntityQuery<MetaDataComponent>().Count(m =>
                    m.EntityPrototype?.ID == FoodFreshnessSystem.ExpiredPrototype), Is.EqualTo(1));
            });
        }
        await pair.CleanReturnAsync();
    }
}
