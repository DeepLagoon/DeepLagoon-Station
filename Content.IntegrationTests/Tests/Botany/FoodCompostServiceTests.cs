using System.Linq;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class FoodCompostServiceTests
{
    [TestCase(0, 0f)]
    [TestCase(9, 0.9f)]
    [TestCase(35, 2f)]
    public async Task OnlySpentOrdinaryFoodNutrientsBecomeSmallOneUseCompost(int nutrients, float credit)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var fruit = EntityUid.Invalid;
        var user = EntityUid.Invalid;
        var tray = EntityUid.Invalid;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            user = e.SpawnEntity("MobHuman", map.GridCoords);
            tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantTrayComponent>(tray);
            e.System<PlantTraySystem>().AdjustNutrient((tray, holder), 10f - holder.NutritionLevel);
            fruit = e.SpawnEntity("FoodTomato", map.GridCoords);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(fruit, "food", out var handle, out var food), Is.True);
            var nutrient = new ReagentId("Nutriment", null);
            var ash = new ReagentId("Ash", null);
            food!.MaxVolume = FixedPoint2.New(nutrients + 15);
            food.SetContents([new(ash, FixedPoint2.New(15))]);
            food.AddReagent(nutrient, FixedPoint2.New(nutrients));
            solutions.UpdateChemicals(handle!.Value);
            // Spoiled raw chemistry cannot jump into the tray before its expiry sweep.
            var timer = e.GetComponent<FoodFreshnessTimerComponent>(fruit);
            timer.LastSample -= timer.Remaining + TimeSpan.FromSeconds(1);
            Assert.That(e.System<FoodFreshnessSystem>().CanUseIngredient(fruit), Is.False);
            var before = new AfterInteractEvent(user, fruit, tray, map.GridCoords, true);
            e.EventBus.RaiseLocalEvent(fruit, before);
            Assert.That(holder.NutritionLevel, Is.EqualTo(10f));
            Assert.That(e.IsQueuedForDeletion(fruit), Is.False);
        });
        await pair.RunTicksSync(120);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            Assert.That(e.EntityExists(fruit), Is.False);
            var waste = e.EntityQuery<ExpiredFoodComponent>().Single();
            Assert.That(waste.CompostNutrition, Is.EqualTo(credit).Within(0.001f));
            Assert.That(e.HasComponent<FoodComponent>(waste.Owner), Is.False);
            Assert.That(e.HasComponent<ProduceComponent>(waste.Owner), Is.False);
            Assert.That(e.HasComponent<SeedComponent>(waste.Owner), Is.False);
            Assert.That(e.HasComponent<SolutionContainerManagerComponent>(waste.Owner), Is.False);
            // Full trays do not waste a player's compost.
            var holder = e.GetComponent<PlantTrayComponent>(tray);
            e.System<PlantTraySystem>().AdjustNutrient((tray, holder), holder.MaxNutritionLevel - holder.NutritionLevel);
            var full = new AfterInteractEvent(user, waste.Owner, tray, map.GridCoords, true);
            e.EventBus.RaiseLocalEvent(waste.Owner, full);
            Assert.That(full.Handled, Is.True);
            Assert.That(e.IsQueuedForDeletion(waste.Owner), Is.False);

            e.System<PlantTraySystem>().AdjustNutrient((tray, holder), 10f - holder.NutritionLevel);
            var first = new AfterInteractEvent(user, waste.Owner, tray, map.GridCoords, true);
            e.EventBus.RaiseLocalEvent(waste.Owner, first);
            Assert.That(first.Handled, Is.True);
            Assert.That(holder.NutritionLevel, Is.EqualTo(10f + credit).Within(0.001f));
            Assert.That(e.IsQueuedForDeletion(waste.Owner), Is.EqualTo(credit > 0));
            var repeat = new AfterInteractEvent(user, waste.Owner, tray, map.GridCoords, true);
            e.EventBus.RaiseLocalEvent(waste.Owner, repeat);
            Assert.That(holder.NutritionLevel, Is.EqualTo(10f + credit).Within(0.001f));
        });
        await pair.CleanReturnAsync();
    }
}
