using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Construction;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Kitchen.Components;
using Content.Shared.Nutrition.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class FoodCookingFreshnessTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: microwaveMealRecipe
  id: FreshnessCookTomatoFixtureRecipe
  result: FoodBreadBun
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  time: 5
  solids:
    FoodTomato: 1
";

    private static TimeSpan Remaining(FoodFreshnessSystem fresh, EntityUid item)
    {
        Assert.That(fresh.TryReadRemaining(item, out var remaining), Is.True);
        return remaining;
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ActualMicrowaveCompletionFreshensOnlyMealsFromUsableIngredients(bool expired)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var fresh = e.System<FoodFreshnessSystem>();
            var machine = e.SpawnEntity("KitchenMicrowave", map.GridCoords);
            var tomato = e.SpawnEntity("FoodTomato", map.GridCoords);
            e.GetComponent<FoodFreshnessTimerComponent>(tomato).Remaining =
                expired ? TimeSpan.Zero : TimeSpan.FromMinutes(1);
            // Put it in actual native storage before its expiry sweep runs.
            Assert.That(e.System<SharedContainerSystem>().Insert(tomato, e.GetComponent<MicrowaveComponent>(machine).Storage), Is.True);
            var active = e.AddComponent<ActiveMicrowaveComponent>(machine);
            active.Recipe = "FreshnessCookTomatoFixtureRecipe";
            active.Portions = 1;
            active.CookTimeRemaining = 0;
            e.System<MicrowaveSystem>().Update(0f);
            var products = e.EntityQuery<MetaDataComponent>().Where(m => m.EntityPrototype?.ID == "FoodBreadBun").ToArray();
            Assert.That(products.Length, Is.EqualTo(expired ? 0 : 1));
            if (!expired)
                Assert.That(Remaining(fresh, products.Single().Owner), Is.EqualTo(TimeSpan.FromMinutes(120)));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ActualManualAssemblyRestartsTimerButRejectedExpiredLayerDoesNot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var fresh = e.System<FoodFreshnessSystem>();
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var bun = e.SpawnEntity("FoodBreadBunBottom", map.GridCoords);
            var start = e.GetComponent<FoodSequenceStartPointComponent>(bun);
            var tomato = e.SpawnEntity("FoodTomato", map.GridCoords);
            e.GetComponent<FoodFreshnessTimerComponent>(tomato).Remaining = TimeSpan.FromMinutes(1);
            var add = new InteractUsingEvent(user, tomato, bun, map.GridCoords);
            e.EventBus.RaiseLocalEvent(bun, add);
            Assert.That(add.Handled, Is.True);
            Assert.That(start.FoodLayers, Has.Count.EqualTo(1));
            Assert.That(Remaining(fresh, bun), Is.EqualTo(TimeSpan.FromMinutes(120)));
            Assert.That(e.IsQueuedForDeletion(tomato), Is.True);

            var timer = e.GetComponent<FoodFreshnessTimerComponent>(bun);
            timer.Remaining = TimeSpan.FromMinutes(10);
            var secondTomato = e.SpawnEntity("FoodTomato", map.GridCoords);
            var second = new InteractUsingEvent(user, secondTomato, bun, map.GridCoords);
            e.EventBus.RaiseLocalEvent(bun, second);
            Assert.That(second.Handled, Is.True);
            Assert.That(start.FoodLayers, Has.Count.EqualTo(2));
            Assert.That(Remaining(fresh, bun), Is.EqualTo(TimeSpan.FromMinutes(120)));

            timer.Remaining = TimeSpan.FromMinutes(17);
            var expiredTomato = e.SpawnEntity("FoodTomato", map.GridCoords);
            e.GetComponent<FoodFreshnessTimerComponent>(expiredTomato).Remaining = TimeSpan.Zero;
            var blocked = new InteractUsingEvent(user, expiredTomato, bun, map.GridCoords);
            e.EventBus.RaiseLocalEvent(bun, blocked);
            Assert.That(start.FoodLayers, Has.Count.EqualTo(2));
            Assert.That(Remaining(fresh, bun), Is.EqualTo(TimeSpan.FromMinutes(17)));
            Assert.That(e.IsQueuedForDeletion(expiredTomato), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(120,45)]
    [TestCase(20,20)]
    [TestCase(0,0)]
    public async Task ActualSliceSpawnCapsTimerAndCannotSliceExpiredSource(int remaining, int expected)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var fresh = e.System<FoodFreshnessSystem>();
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var onion = e.SpawnEntity("FoodOnion", map.GridCoords);
            e.GetComponent<FoodFreshnessTimerComponent>(onion).Remaining = TimeSpan.FromMinutes(remaining);

            var slice = e.System<SliceableFoodSystem>().Slice(onion, user);
            if (remaining == 0)
                Assert.That(slice, Is.EqualTo(EntityUid.Invalid));
            else
                Assert.That(Remaining(fresh, slice), Is.EqualTo(TimeSpan.FromMinutes(expected)));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SuccessfulThermalFoodReplacementRefreshesButDoughShapingCarriesRemaining()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var fresh = e.System<FoodFreshnessSystem>();
            var construction = e.System<ConstructionSystem>();
            var dough = e.SpawnEntity("FoodDoughSlice", map.GridCoords);
            Assert.That(fresh.StartPreparedFood(dough), Is.True);
            e.GetComponent<FoodFreshnessTimerComponent>(dough).Remaining = TimeSpan.FromMinutes(17);
            // Exercise the real successful replacement; graph has a Rolling tool step, not heating.
            Assert.That(construction.ChangeNode(dough, null, "rolled"), Is.True);
            var rope = e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "FoodDoughRope").Owner;
            Assert.That(Remaining(fresh, rope), Is.EqualTo(TimeSpan.FromMinutes(17)));

            var mushroom = e.SpawnEntity("FoodSpaceshroom", map.GridCoords);
            Assert.That(fresh.StartPreparedFood(mushroom), Is.True);
            e.GetComponent<FoodFreshnessTimerComponent>(mushroom).Remaining = TimeSpan.FromMinutes(5);
            // Actual completed native graph edge has an existing temperature step.
            Assert.That(construction.ChangeNode(mushroom, null, "cooked spaceshroom"), Is.True);
            var cooked = e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "FoodSpaceshroomCooked").Owner;
            Assert.That(Remaining(fresh, cooked), Is.EqualTo(TimeSpan.FromMinutes(120)));
        });
        await pair.CleanReturnAsync();
    }
}
