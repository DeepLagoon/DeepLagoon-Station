#nullable enable annotations

using System.Collections.Generic;
using System.Linq;
using Content.Server.EntityEffects.Effects;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reaction;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class FoodCraftingReactionScopeTests
{
    private static readonly ProtoId<ReactionPrototype> Meatification = "Meatification";
    private static readonly ProtoId<ReactionPrototype> Ketchup = "CookingKetchup";

    [Test]
    public async Task EveryCulinaryEntityReactionRespectsOnlyPreparedDishes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var proto = pair.Server.ResolveDependency<IPrototypeManager>();
            var allowed = new Dictionary<string, string>
            {
                ["Curdling"] = "FoodCheese",
                ["ChevreCurdling"] = "FoodChevre",
                ["CreateDough"] = "FoodDough",
                ["CreateCornmealDough"] = "FoodDoughCornmeal",
                ["CreateTortillaDough"] = "FoodDoughTortilla",
                ["CreateRiceDough"] = "FoodRiceDough",
                ["CreateDoughCotton"] = "FoodDoughCotton",
                ["CreateCakeBatter"] = "FoodCakeBatter",
                ["CreateButter"] = "FoodButter",
                ["CreatePieDough"] = "FoodDoughPie",
                ["CreateVeganCakeBatter"] = "FoodCakeBatter",
                ["CreateTofu"] = "FoodTofu",
                ["CreateMeatball"] = "FoodMeatMeatball",
                ["CreateChocolate"] = "FoodSnackChocolateBar",
                ["CurdlingCurdCheese"] = "FoodCurdCheese",
                ["CurdlingMozzarella"] = "FoodMozzarella",
            };
            Assert.That(proto.EnumeratePrototypes<ReactionPrototype>().Where(r => r.FoodCrafting).Select(r => r.ID),
                Is.EquivalentTo(allowed.Keys), "Choose only culinary entity recipes, never general reagent reactions.");
            // This existing chemistry transformation is intentionally not classified as ordinary cooking.
            Assert.That(proto.Index(Meatification).FoodCrafting, Is.False);
            foreach (var (id, output) in allowed)
            {
                var reaction = proto.Index<ReactionPrototype>(id);
                var effect = reaction.Effects.OfType<CreateEntityReactionEffect>().Single();
                Assert.That(effect.Entity.Id, Is.EqualTo(output), id);
                Assert.That(reaction.Products, Is.Empty, id);
                var ingredients = reaction.Reactants.Select(r => new ReagentQuantity(new ReagentId(r.Key.Id, null), r.Value.Amount)).ToList();
                var mixer = reaction.MixingCategories == null ? null : new ReactionMixerComponent { ReactionTypes = reaction.MixingCategories.ToList() };
                var dish = e.SpawnAttachedTo("DLFoodCornPotatoChowder", map.GridCoords);
                Assert.That(solutions.TryGetSolution(dish, "food", out var protectedHolder, out var prepared), Is.True);
                Assert.That(prepared!.PreventFoodCrafting, Is.True);
                // Improved-harvest composition can expand beyond the stock 35u dish; don't clip the fixture.
                prepared.MaxVolume = FixedPoint2.New(100);
                prepared.SetContents(ingredients);
                var before = e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == output);
                solutions.UpdateChemicals(protectedHolder!.Value, mixerComponent: mixer);
                Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == output), Is.EqualTo(before), id);
                Assert.That(prepared.Volume.Value, Is.EqualTo(ingredients.Sum(r => r.Quantity.Value)), id);
                foreach (var reagent in ingredients)
                    Assert.That(prepared.GetReagentQuantity(reagent.Reagent), Is.EqualTo(reagent.Quantity), id);

                var ordinary = e.SpawnAttachedTo("LargeBeaker", map.GridCoords);
                Assert.That(solutions.TryGetDrainableSolution(ordinary, out var holder, out var ordinarySolution), Is.True);
                Assert.That(ordinarySolution!.PreventFoodCrafting, Is.False);
                ordinarySolution.SetContents(ingredients);
                solutions.UpdateChemicals(holder!.Value, mixerComponent: mixer);
                var made = e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == output) - before;
                Assert.That(made, Is.EqualTo((int)effect.Number), id);
                foreach (var (reagent, reactant) in reaction.Reactants)
                    Assert.That(ordinarySolution.GetTotalPrototypeQuantity(reagent), Is.EqualTo(reactant.Catalyst ? reactant.Amount : FixedPoint2.Zero), id);
                TestContext.Out.WriteLine($"{id}: protected retains {prepared.Volume}u; ordinary creates {made} {output}");
            }

            var sauceDish = e.SpawnAttachedTo("DLFoodCornPotatoChowder", map.GridCoords);
            Assert.That(solutions.TryGetSolution(sauceDish, "food", out var sauceHolder, out var sauce), Is.True);
            Assert.That(proto.Index(Ketchup).FoodCrafting, Is.False);
            sauce!.SetContents([new(new ReagentId("JuiceTomato", null), FixedPoint2.New(2)), new(new ReagentId("Sugar", null), FixedPoint2.New(1))]);
            solutions.UpdateChemicals(sauceHolder!.Value);
            Assert.That(sauce.GetTotalPrototypeQuantity("Ketchup"), Is.EqualTo(FixedPoint2.New(3)));
            Assert.That(sauce.Volume, Is.EqualTo(FixedPoint2.New(3)));
        });
        await pair.CleanReturnAsync();
    }
}
