#nullable enable annotations

using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen;
using Content.Shared.Kitchen.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class MicrowavePortionGuardTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: microwaveMealRecipe
  id: SelectorFreshnessTaggedGuardRecipe
  result: FoodBreadBun
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  time: 5
  reagents:
    Blood: 5
";

    [TestPrototypes]
    private const string AssemblerPrototypes = @"
- type: entity
  id: CookAssemblerSolidFixture
  parent: FoodTomato

- type: microwaveMealRecipe
  id: CookAssemblerLiquidFixture
  result: FoodBreadBun
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  time: 5
  recipeType: Assembler
  solids:
    CookAssemblerSolidFixture: 1
  reagents:
    Water: 1
";

    [TestCase(false)]
    [TestCase(true)]
    public async Task AssemblerOnlyStartsForLiquidItCanActuallySpend(bool supplyBeaker)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var recipeManager = pair.Server.ResolveDependency<RecipeManager>();
            Assert.That(recipeManager.Recipes.SingleOrDefault(r => r.ID == "CookAssemblerLiquidFixture"),
                Is.SameAs(prototypes.Index<FoodRecipePrototype>("CookAssemblerLiquidFixture")),
                "A public recipe loaded after startup must be discoverable by the real assembler.");
            var assembler = e.SpawnEntity("KitchenAssembler", map.GridCoords);
            var machine = e.GetComponent<MicrowaveComponent>(assembler);
            var power = e.GetComponent<Content.Server.Power.Components.ApcPowerReceiverComponent>(assembler);
            power.NeedsPower = false;
            power.Powered = true;
            var ingredient = e.SpawnEntity("CookAssemblerSolidFixture", map.GridCoords);
            var solutions = e.System<SharedSolutionContainerSystem>();
            var water = new ReagentId("Water", null);
            Assert.That(solutions.TryGetSolution(ingredient, "food", out var solid, out var food), Is.True);
            food!.SetContents([new(water, FixedPoint2.New(1))]);
            solutions.UpdateChemicals(solid!.Value);
            Assert.That(solutions.TryGetDrainableSolution(ingredient, out _, out _), Is.False);
            var containers = e.System<SharedContainerSystem>();
            Assert.That(containers.Insert(ingredient, machine.Storage), Is.True);
            if (supplyBeaker)
            {
                var beaker = e.SpawnEntity("Beaker", map.GridCoords);
                Assert.That(solutions.TryGetDrainableSolution(beaker, out var holder, out var liquid), Is.True);
                liquid!.SetContents([new(water, FixedPoint2.New(1))]);
                solutions.UpdateChemicals(holder!.Value);
                Assert.That(containers.Insert(beaker, machine.Storage), Is.True);
            }

            e.EventBus.RaiseLocalEvent(assembler, new Content.Shared._NF.Kitchen.Components.AssemblerStartCookMessage());
            Assert.That(e.TryGetComponent<ActiveMicrowaveComponent>(assembler, out var active), Is.EqualTo(supplyBeaker));
            if (!supplyBeaker)
            {
                Assert.That(e.IsQueuedForDeletion(ingredient), Is.False);
                Assert.That(food.GetReagentQuantity(water), Is.EqualTo(FixedPoint2.New(1)));
                return;
            }
            Assert.That(active!.Recipe?.Id, Is.EqualTo("CookAssemblerLiquidFixture"));
            active.CookTimeRemaining = 0;
            e.System<MicrowaveSystem>().Update(0f);
            var dish = e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "FoodBreadBun").Owner;
            Assert.That(solutions.TryGetSolution(dish, "food", out _, out var result), Is.True);
            // The vegetable's water is not erased, and the beaker payment is not doubled.
            Assert.That(result!.GetReagentQuantity(water), Is.EqualTo(FixedPoint2.New(1)));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HotReloadedPublicRecipeIsIndexedAndBecomesHiddenWhenSecret()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        await pair.Server.WaitAssertion(() =>
        {
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var recipes = pair.Server.ResolveDependency<RecipeManager>();
            const string id = "CookGuardHotReloadFixture";
            Assert.That(recipes.Recipes.Any(r => r.ID == id), Is.False);
            void Reload(bool secret, bool overwrite)
            {
                var changed = new Dictionary<Type, HashSet<string>>();
                prototypes.LoadString($"""
                    - type: microwaveMealRecipe
                      id: {id}
                      name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
                      result: FoodBreadBun
                      time: 5
                      secretRecipe: {(secret ? "true" : "false")}
                      recipeType: Assembler
                      solids:
                        CookAssemblerSolidFixture: 1
                      reagents:
                        Water: 2
                    """, overwrite: overwrite, changed: changed);
                prototypes.ReloadPrototypes(changed);
            }

            Reload(false, false);
            var active = recipes.Recipes.Single(r => r.ID == id);
            Assert.That(active, Is.SameAs(prototypes.Index<FoodRecipePrototype>(id)));
            Assert.That(active.IngredientsReagents["Water"], Is.EqualTo(FixedPoint2.New(2)));
            Assert.That(recipes.SolidAppears("CookAssemblerSolidFixture"), Is.True);

            Reload(true, true);
            Assert.That(prototypes.Index<FoodRecipePrototype>(id).SecretRecipe, Is.True);
            Assert.That(recipes.Recipes.Any(r => r.ID == id), Is.False);
            Assert.That(recipes.Recipes.Count(r => r.ID == "CookAssemblerLiquidFixture"), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task MissingQueuedIngredientsCannotProduceUnpaidPortions(int missing)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var oven = e.SpawnEntity("KitchenElectricRange", map.GridCoords);
            var machine = e.GetComponent<MicrowaveComponent>(oven);
            var containers = e.System<SharedContainerSystem>();
            var dough = new[]
            {
                e.SpawnEntity("FoodDoughSlice", map.GridCoords),
                e.SpawnEntity("FoodDoughSlice", map.GridCoords)
            };
            foreach (var item in dough)
                Assert.That(containers.Insert(item, machine.Storage), Is.True);

            // The real completion path with a start-time recipe for two portions.
            var active = e.AddComponent<ActiveMicrowaveComponent>(oven);
            active.Recipe = "RecipeBun";
            active.Portions = 2;
            active.CookTimeRemaining = 0;
            for (var i = 0; i < missing; i++)
                e.QueueDeleteEntity(dough[i]); // still potentially in machine until deletion queue flush

            e.System<MicrowaveSystem>().Update(0f);
            Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == "FoodBreadBun"),
                Is.EqualTo(2 - missing));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TaggedReagentMustBeActuallyDrainableAndConsumed(bool drainable)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var oven = e.SpawnEntity("KitchenMicrowave", map.GridCoords);
            var machine = e.GetComponent<MicrowaveComponent>(oven);
            var source = e.SpawnEntity(drainable ? "Beaker" : "FoodTomato", map.GridCoords);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Entity<SolutionComponent>? solutionEntity;
            Solution? solution;
            Assert.That(drainable
                ? solutions.TryGetDrainableSolution(source, out solutionEntity, out solution)
                : solutions.TryGetSolution(source, "food", out solutionEntity, out solution), Is.True);
            var tagged = new ReagentId("Blood", new List<ReagentData> { new DnaData { DNA = "selector-guard" } });
            solution!.MaxVolume += 5;
            Assert.That(solutions.TryAddReagent(solutionEntity!.Value, tagged, 5, out var accepted), Is.True);
            Assert.That(accepted, Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(solutions.TryGetDrainableSolution(source, out _, out _), Is.EqualTo(drainable));
            Assert.That(e.System<SharedContainerSystem>().Insert(source, machine.Storage), Is.True);
            var active = e.AddComponent<ActiveMicrowaveComponent>(oven);
            active.Recipe = "SelectorFreshnessTaggedGuardRecipe";
            active.Portions = 1;
            active.CookTimeRemaining = 0;

            e.System<MicrowaveSystem>().Update(0f);
            Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == "FoodBreadBun"),
                Is.EqualTo(drainable ? 1 : 0));
            Assert.That(solution.GetReagentQuantity(tagged), Is.EqualTo(FixedPoint2.New(drainable ? 0 : 5)));
        });
        await pair.CleanReturnAsync();
    }
}
