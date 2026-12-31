#nullable enable annotations

using System;
using System.Globalization;
using System.Linq;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared._NF.Kitchen.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen;
using Content.Shared.Kitchen.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class HydroponicKitchenRecipeTests
{
    [Test]
    public async Task OrdinaryBeakerStillMakesTortillaDough()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var beaker = e.SpawnEntity("Beaker", map.GridCoords);
            Assert.That(solutions.TryGetDrainableSolution(beaker, out var holder, out var liquid), Is.True);
            var cornmeal = new ReagentId("Cornmeal", null);
            var water = new ReagentId("Water", null);
            liquid!.SetContents([new(cornmeal, FixedPoint2.New(15)), new(water, FixedPoint2.New(10))]);
            solutions.UpdateChemicals(holder!.Value);
            Assert.That(liquid.GetReagentQuantity(cornmeal), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(liquid.GetReagentQuantity(water), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == "FoodDoughTortilla"), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("DLRecipeCarrotAppleSlaw", "KitchenAssembler")]
    [TestCase("DLRecipeCornPotatoChowder", "KitchenMicrowave")]
    [TestCase("DLRecipeCornPotatoChowder", "KitchenElectricRange")]
    [TestCase("DLRecipeRoastedEggplantSpread", "KitchenElectricRange")]
    public async Task PaidHarvestKeepsCompositionAndMakesOneLocalizedDish(string id, string appliance)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var proto = pair.Server.ResolveDependency<IPrototypeManager>();
            var recipe = proto.Index<FoodRecipePrototype>(id);
            var localization = pair.Server.ResolveDependency<ILocalizationManager>();
            var oldCulture = localization.DefaultCulture!;
            try
            {
                string? previous = null;
                foreach (var culture in new[] { "en-US", "ru-RU" })
                {
                    localization.SetCulture(CultureInfo.GetCultureInfo(culture));
                    var entityName = localization.GetString("ent-" + recipe.Result.Id);
                    Assert.That(recipe.Name, Is.EqualTo(entityName));
                    Assert.That(recipe.Name, Is.Not.Empty.And.Not.EqualTo(previous));
                    previous = recipe.Name;
                }
            }
            finally
            {
                localization.DefaultCulture = oldCulture;
            }

            var solutions = e.System<SharedSolutionContainerSystem>();
            var containers = e.System<SharedContainerSystem>();
            var machine = e.SpawnEntity(appliance, map.GridCoords);
            var component = e.GetComponent<MicrowaveComponent>(machine);
            var power = e.GetComponent<ApcPowerReceiverComponent>(machine);
            power.NeedsPower = false;
            power.Powered = true;
            var ash = new ReagentId("Ash", null);
            var watermark = FixedPoint2.FromCents(37);
            var marked = false;
            foreach (var (ingredient, count) in recipe.IngredientsSolids)
            {
                Assert.That(count, Is.EqualTo(FixedPoint2.New(1)));
                var solid = e.SpawnEntity(ingredient, map.GridCoords);
                if (ingredient.Id != "FoodBowlBig" && !marked)
                {
                    Assert.That(solutions.TryGetSolution(solid, "food", out var holder, out var food), Is.True);
                    food!.AddReagent(ash, watermark);
                    if (id == "DLRecipeCornPotatoChowder")
                        food.AddReagent(new ReagentId("Water", null), FixedPoint2.FromCents(63));
                    food.MaxVolume = FixedPoint2.Max(food.MaxVolume, food.Volume);
                    solutions.UpdateChemicals(holder!.Value);
                    marked = true;
                }
                Assert.That(containers.Insert(solid, component.Storage), Is.True);
            }
            Assert.That(marked, Is.True);
            EntityUid? beaker = null;
            if (recipe.IngredientsReagents.Count != 0)
            {
                Assert.That(recipe.IngredientsReagents.Count, Is.EqualTo(1));
                var water = recipe.IngredientsReagents["Water"];
                beaker = e.SpawnEntity("Beaker", map.GridCoords);
                Assert.That(solutions.TryGetDrainableSolution(beaker.Value, out var holder, out var liquid), Is.True);
                liquid!.SetContents([new(new ReagentId("Water", null), water + FixedPoint2.New(2))]);
                solutions.UpdateChemicals(holder!.Value);
                Assert.That(containers.Insert(beaker.Value, component.Storage), Is.True);
            }

            var kitchen = e.System<MicrowaveSystem>();
            if (appliance == "KitchenAssembler")
                e.EventBus.RaiseLocalEvent(machine, new AssemblerStartCookMessage());
            else
            {
                component.CurrentCookTimerTime = recipe.CookTime;
                kitchen.Wzhzhzh(machine, component, null);
            }
            Assert.That(e.TryGetComponent<ActiveMicrowaveComponent>(machine, out var active), Is.True);
            Assert.That(active!.Recipe?.Id, Is.EqualTo(id), "No simpler stock recipe may shadow the actual ingredients.");
            Assert.That(active.Portions, Is.EqualTo(1));
            active.CookTimeRemaining = 0;
            kitchen.Update(0f);
            var dish = e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == recipe.Result.Id).Owner;
            Assert.That(solutions.TryGetSolution(dish, "food", out _, out var result), Is.True);
            Assert.That(result!.GetReagentQuantity(ash), Is.EqualTo(watermark));
            Assert.That(e.GetComponent<FoodComponent>(dish).Trash.Select(x => x.Id), Does.Contain("FoodBowlBig"));
            Assert.That(e.System<FoodFreshnessSystem>().TryReadRemaining(dish, out var left), Is.True);
            Assert.That(left, Is.EqualTo(TimeSpan.FromMinutes(120)));
            if (beaker != null)
            {
                Assert.That(solutions.TryGetDrainableSolution(beaker.Value, out _, out var remaining), Is.True);
                var water = new ReagentId("Water", null);
                Assert.That(remaining!.GetReagentQuantity(water), Is.EqualTo(FixedPoint2.New(2)));
                // Exactly the paid 10 u of broth, plus the 0.63 u in our vegetable.
                Assert.That(result.GetReagentQuantity(water), Is.EqualTo(FixedPoint2.FromCents(1063)));
                Assert.That(result.GetReagentQuantity(new ReagentId("Cornmeal", null)), Is.EqualTo(FixedPoint2.New(15)));
                Assert.That(result.GetReagentQuantity(new ReagentId("Nutriment", null)), Is.EqualTo(FixedPoint2.New(15)));
                Assert.That(result.GetReagentQuantity(new ReagentId("Vitamin", null)), Is.EqualTo(FixedPoint2.New(4)));
                Assert.That(result.Volume, Is.EqualTo(FixedPoint2.New(45)));
                Assert.That(result.MaxVolume, Is.EqualTo(result.Volume));
                Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == "FoodDoughTortilla"), Is.Zero);

                // Repeated solution updates (e.g. handling or heating) still do not
                // create free dough inside the finished dish.
                Assert.That(solutions.TryGetSolution(dish, "food", out var cookedHolder, out _), Is.True);
                solutions.UpdateChemicals(cookedHolder!.Value);
                Assert.That(result.GetReagentQuantity(water), Is.EqualTo(FixedPoint2.FromCents(1063)));
                Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == "FoodDoughTortilla"), Is.Zero);
            }
        });
        await pair.CleanReturnAsync();
    }
}
