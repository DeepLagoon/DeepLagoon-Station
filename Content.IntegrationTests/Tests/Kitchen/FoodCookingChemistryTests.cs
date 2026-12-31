using System.Linq;
using System.Threading.Tasks;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class FoodCookingChemistryTests
{

    [TestCase(false)]
    [TestCase(true)]
    public async Task GrilledSteakKeepsAddedReagentsButNeverCountsAlreadyCookedProteinTwice(bool alreadyCooked)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var raw = e.SpawnEntity("FoodMeat", map.GridCoords);
            var reference = e.SpawnEntity("FoodMeatCooked", map.GridCoords);
            Assert.That(solutions.TryGetSolution(raw, "food", out var holder, out var actual), Is.True);
            Assert.That(solutions.TryGetSolution(reference, "food", out _, out var standard), Is.True);
            var uncookedProtein = new ReagentId("UncookedAnimalProteins", null);
            var protein = new ReagentId("Protein", null);
            var additive = new ReagentId("Vitamin", null);
            var baseProtein = standard!.GetReagentQuantity(protein);
            var baseVitamin = standard.GetReagentQuantity(additive);
            // Stock meat has no unused capacity. Sample an actual portion, like
            // a bite, before injecting; don't silently overflow the paid additive.
            var bite = solutions.SplitSolution(holder!.Value, FixedPoint2.New(2));
            var paidProtein = baseProtein - bite.GetReagentQuantity(uncookedProtein);
            Assert.That(paidProtein, Is.GreaterThan(FixedPoint2.Zero));
            if (alreadyCooked)
            {
                var old = actual!.RemoveReagent(uncookedProtein, FixedPoint2.New(2));
                Assert.That(old, Is.EqualTo(FixedPoint2.New(2)));
                actual.AddReagent(protein, old);
            }
            solutions.UpdateChemicals(holder!.Value);
            var injection = new Solution();
            injection.AddReagent(additive, FixedPoint2.New(1));
            Assert.That(solutions.TryTransferSolution(holder.Value, injection, FixedPoint2.New(1)), Is.True);
            Assert.That(injection.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(actual!.GetReagentQuantity(additive), Is.EqualTo(FixedPoint2.New(1)));
            // Complete the actual MeatSteak thermal graph edge; the native result
            // has a different protein yield from its input (it is not a copy).
            Assert.That(e.System<Content.Server.Construction.ConstructionSystem>().ChangeNode(raw, null, "meat steak"), Is.True);
            var cooked = e.EntityQuery<MetaDataComponent>().Single(m => m.Owner != reference && m.EntityPrototype?.ID == "FoodMeatCooked").Owner;
            Assert.That(solutions.TryGetSolution(cooked, "food", out _, out var dish), Is.True);
            Assert.That(dish!.GetReagentQuantity(additive), Is.EqualTo(baseVitamin + FixedPoint2.New(1)));
            Assert.That(dish.GetReagentQuantity(uncookedProtein), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(dish.GetReagentQuantity(protein), Is.EqualTo(paidProtein));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task GrillingCannotTurnNativeMassLossIntoNewInjectableRoom(bool fillMeat)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            // Stock FoodMeat is already full (18/18) and the stock result
            // naturally has no spare room. Use the same native thermal graph
            // mechanism with an explicitly generous result prototype, so a bug
            // restoring unspent stock capacity cannot pass this assertion.
            var raw = e.SpawnEntity("CookChemGrillRawFixture", map.GridCoords);
            Assert.That(solutions.TryGetInjectableSolution(raw, out var holder, out var meat), Is.True);
            solutions.SplitSolution(holder!.Value, FixedPoint2.New(2));
            Assert.That(meat!.AvailableVolume, Is.EqualTo(FixedPoint2.New(2)));
            var additive = new ReagentId("Vitamin", null);
            var paid = fillMeat ? meat.AvailableVolume : FixedPoint2.Zero;
            if (fillMeat)
            {
                var syringe = new Solution();
                syringe.AddReagent(additive, paid);
                Assert.That(solutions.TryTransferSolution(holder!.Value, syringe, paid), Is.True);
            }
            var empty = meat!.AvailableVolume;
            Assert.That(e.System<Content.Server.Construction.ConstructionSystem>().ChangeNode(raw, null, "meat steak"), Is.True);
            var cooked = e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "CookChemGrillCookedFixture").Owner;
            Assert.That(solutions.TryGetInjectableSolution(cooked, out _, out var steak), Is.True);
            Assert.That(steak!.AvailableVolume, Is.EqualTo(empty));
            Assert.That(steak.GetReagentQuantity(additive), Is.EqualTo(paid));
            Assert.That(steak.MaxVolume, Is.EqualTo(steak.Volume + empty));
            Assert.That(steak.MaxVolume, Is.LessThan(FixedPoint2.New(20)));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ManualBurgerOnlyInheritsSpaceTheCookCouldFillBeforeAssembly(bool tomato)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var bun = e.SpawnEntity("FoodBreadBunBottom", map.GridCoords);
            Assert.That(solutions.TryGetInjectableSolution(bun, out var holder, out var baseFood), Is.True);
            var additive = new ReagentId("Vitamin", null);
            var syringe = new Solution();
            syringe.AddReagent(additive, baseFood!.AvailableVolume);
            Assert.That(solutions.TryTransferSolution(holder!.Value, syringe, syringe.Volume), Is.True);
            Assert.That(baseFood.AvailableVolume, Is.EqualTo(FixedPoint2.Zero));

            var ingredient = e.SpawnEntity(tomato ? "FoodTomato" : "FoodCheeseSlice", map.GridCoords);
            Assert.That(solutions.TryGetSolution(ingredient, "food", out var solid, out var layer), Is.True);
            Assert.That(solutions.TryGetInjectableSolution(ingredient, out _, out _), Is.EqualTo(tomato));
            if (tomato)
            {
                layer!.MaxVolume = layer.Volume + FixedPoint2.FromCents(101);
                solutions.UpdateChemicals(solid!.Value);
            }
            else
                Assert.That(solutions.TryGetRefillableSolution(ingredient, out _, out _), Is.False);
            Assert.That(layer!.AvailableVolume, Is.GreaterThan(FixedPoint2.Zero));
            var paidVolume = baseFood.Volume + layer.Volume;
            var expectedRoom = tomato ? layer.AvailableVolume : FixedPoint2.Zero;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var add = new Content.Shared.Interaction.InteractUsingEvent(user, ingredient, bun, map.GridCoords);
            e.EventBus.RaiseLocalEvent(bun, add);
            Assert.That(add.Handled, Is.True);
            Assert.That(e.IsQueuedForDeletion(ingredient), Is.True);
            Assert.That(baseFood.Volume, Is.EqualTo(paidVolume));
            Assert.That(baseFood.AvailableVolume, Is.EqualTo(expectedRoom));
        });
        await pair.CleanReturnAsync();
    }

    [TestPrototypes]
    private const string Prototypes = @"
- type: constructionGraph
  id: CookChemGrillGraphFixture
  start: start
  graph:
  - node: start
    edges:
    - to: meat steak
      steps:
      - minTemperature: 335
  - node: meat steak
    entity: CookChemGrillCookedFixture

- type: entity
  id: CookChemGrillRawFixture
  parent: FoodMeat
  components:
  - type: Construction
    graph: CookChemGrillGraphFixture
    node: start

- type: entity
  id: CookChemGrillCookedFixture
  parent: FoodMeatCooked
  components:
  - type: Construction
    graph: CookChemGrillGraphFixture
    node: meat steak
  - type: SolutionContainerManager
    solutions:
      food:
        maxVol: 20
        reagents:
        - ReagentId: Nutriment
          Quantity: 10
        - ReagentId: Protein
          Quantity: 5

- type: entity
  id: CookChemTomatoFixture
  parent: FoodTomato
  components:
  - type: SolutionContainerManager
    solutions:
      food:
        maxVol: 20
        reagents:
        - ReagentId: Nutriment
          Quantity: 2

- type: entity
  id: CookChemDishFixture
  parent: FoodBreadBun
  components:
  - type: SolutionContainerManager
    solutions:
      food:
        maxVol: 3
        reagents:
        - ReagentId: Nutriment
          Quantity: 2
        - ReagentId: Sugar
          Quantity: 1

- type: microwaveMealRecipe
  id: CookChemRecipeFixture
  result: CookChemDishFixture
  resultCount: 3
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  time: 5
  solids:
    CookChemTomatoFixture: 1
  reagents:
    Water: 1

- type: entity
  id: CookChemRawFixture
  parent: FoodMeat
  components:
  - type: SolutionContainerManager
    solutions:
      food:
        maxVol: 20
        reagents:
        - ReagentId: UncookedAnimalProteins
          Quantity: 2
        - ReagentId: Egg
          Quantity: 1

- type: entity
  id: CookChemThermalDishFixture
  parent: FoodBreadBun
  components:
  - type: SolutionContainerManager
    solutions:
      food:
        maxVol: 10
        reagents:
        - ReagentId: Protein
          Quantity: 2
        - ReagentId: EggCooked
          Quantity: 1

- type: microwaveMealRecipe
  id: CookChemThermalRecipeFixture
  result: CookChemThermalDishFixture
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  time: 5
  recipeType:
  - Microwave
  - Assembler
  solids:
    CookChemRawFixture: 1
";

    [TestCase(true)]
    [TestCase(false)]
    public async Task PaidSolidIsDistributedOnceAndUnspentBeakerStaysIntact(bool enoughWater)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var containers = e.System<SharedContainerSystem>();
            var machine = e.SpawnEntity("KitchenMicrowave", map.GridCoords);
            var tray = e.GetComponent<MicrowaveComponent>(machine).Storage;
            var tomato = e.SpawnEntity("CookChemTomatoFixture", map.GridCoords);
            var beaker = e.SpawnEntity("Beaker", map.GridCoords);
            Assert.That(solutions.TryGetSolution(tomato, "food", out var solid, out var food), Is.True);
            Assert.That(solutions.TryGetDrainableSolution(beaker, out var liquid, out var fluid), Is.True);
            var blood = new ReagentId("Blood", [new DnaData { DNA = "cook-test" }]);
            var water = new ReagentId("Water", null);
            var nutriment = new ReagentId("Nutriment", null);
            var sugar = new ReagentId("Sugar", null);
            var ash = new ReagentId("Ash", null);
            food!.SetContents([new(nutriment, FixedPoint2.New(7)), new(blood, FixedPoint2.FromCents(101))]);
            solutions.UpdateChemicals(solid!.Value);
            fluid!.SetContents([new(water, FixedPoint2.FromCents(enoughWater ? 317 : 50)), new(ash, FixedPoint2.New(2))]);
            solutions.UpdateChemicals(liquid!.Value);
            Assert.That(containers.Insert(tomato, tray), Is.True);
            Assert.That(containers.Insert(beaker, tray), Is.True);
            var active = e.AddComponent<ActiveMicrowaveComponent>(machine);
            active.Recipe = "CookChemRecipeFixture";
            active.Portions = 2; // second portion has no matching solid
            active.CookTimeRemaining = 0;
            e.System<MicrowaveSystem>().Update(0f);
            var dishes = e.EntityQuery<MetaDataComponent>().Where(m => m.EntityPrototype?.ID == "CookChemDishFixture").ToArray();
            Assert.That(dishes.Length, Is.EqualTo(enoughWater ? 3 : 0));
            Assert.That(fluid.GetReagentQuantity(water).Value, Is.EqualTo(enoughWater ? 217 : 50));
            Assert.That(fluid.GetReagentQuantity(ash).Value, Is.EqualTo(200));
            if (!enoughWater)
            {
                Assert.That(e.Deleted(tomato) || e.IsQueuedForDeletion(tomato), Is.False);
                Assert.That(food.GetReagentQuantity(blood).Value, Is.EqualTo(101));
                return;
            }

            var results = dishes.Select(d =>
            {
                Assert.That(solutions.TryGetSolution(d.Owner, "food", out _, out var solution), Is.True);
                Assert.That(solution!.MaxVolume, Is.GreaterThanOrEqualTo(solution.Volume));
                Assert.That(solution.GetReagentQuantity(water).Value, Is.Zero);
                Assert.That(solution.GetReagentQuantity(ash).Value, Is.Zero);
                return solution;
            }).ToArray();
            Assert.That(results.Sum(d => d.GetReagentQuantity(blood).Value), Is.EqualTo(101));
            Assert.That(results.Sum(d => d.GetReagentQuantity(nutriment).Value), Is.EqualTo(1100));
            Assert.That(results.Sum(d => d.GetReagentQuantity(sugar).Value), Is.EqualTo(300));
            Assert.That(results.Select(d => d.GetReagentQuantity(blood).Value).Order(), Is.EqualTo(new[]{33,34,34}));
        });
        await pair.CleanReturnAsync();
    }


    [TestCase(1000)]
    [TestCase(733)]
    public async Task CuttingTheActualBurgerBunDoesNotRestoreStockFillOrLoseItsAdditive(int total)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var knife = e.SpawnEntity("KitchenKnife", map.GridCoords);
            var bun = e.SpawnEntity("FoodBreadBun", map.GridCoords);
            e.System<Content.Shared.Tag.TagSystem>().TryAddTag(user, "InstantDoAfters");
            Assert.That(e.System<Content.Shared.Hands.EntitySystems.SharedHandsSystem>().TryPickupAnyHand(user, knife), Is.True);
            Assert.That(solutions.TryGetSolution(bun, "food", out var holder, out var food), Is.True);
            var additive = new ReagentId("Vitamin", null);
            var nutriment = new ReagentId("Nutriment", null);
            food!.SetContents([new(nutriment, FixedPoint2.FromCents(603)), new(additive, FixedPoint2.FromCents(total - 603))]);
            solutions.UpdateChemicals(holder!.Value);
            // Bun halves do not use SliceableFood; this is the native knife's after-interaction.
            var cut = new Content.Shared.Interaction.AfterInteractEvent(user, knife, bun, map.GridCoords, true);
            e.EventBus.RaiseLocalEvent(knife, cut);
            Assert.That(cut.Handled, Is.True);
            var results = e.EntityQuery<MetaDataComponent>().Where(m => m.EntityPrototype?.ID is "FoodBreadBunTop" or "FoodBreadBunBottom").ToArray();
            Assert.That(results, Has.Length.EqualTo(2));
            var vitaminTotal = 0;
            var nutrimentTotal = 0;
            var emptySpace = 0;
            foreach (var result in results)
            {
                Assert.That(solutions.TryGetSolution(result.Owner, "food", out _, out var half), Is.True);
                vitaminTotal += half!.GetReagentQuantity(additive).Value;
                nutrimentTotal += half.GetReagentQuantity(nutriment).Value;
                emptySpace += half.AvailableVolume.Value;
            }
            Assert.That(vitaminTotal, Is.EqualTo(total - 603));
            Assert.That(nutrimentTotal, Is.EqualTo(603));
            Assert.That(emptySpace, Is.EqualTo(1000 - total));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("KitchenMicrowave", true)]
    [TestCase("KitchenAssembler", false)]
    public async Task ThermalRecipesCookRawReagentsWithoutDuplicatingDefaultProtein(string machinePrototype, bool heated)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var machine = e.SpawnEntity(machinePrototype, map.GridCoords);
            var tray = e.GetComponent<MicrowaveComponent>(machine).Storage;
            var ingredient = e.SpawnEntity("CookChemRawFixture", map.GridCoords);
            Assert.That(solutions.TryGetSolution(ingredient, "food", out var solid, out var food), Is.True);
            var raw = new ReagentId("UncookedAnimalProteins", null);
            var protein = new ReagentId("Protein", null);
            var egg = new ReagentId("Egg", null);
            var cookedEgg = new ReagentId("EggCooked", null);
            var ash = new ReagentId("Ash", null);
            // Both already-cooked and raw amounts coexist. Final preparation must
            // cook the rest of the paid ingredient without adding the default twice.
            food!.SetContents([new(raw, FixedPoint2.New(3)), new(protein, FixedPoint2.New(2)),
                new(egg, FixedPoint2.New(1)), new(ash, FixedPoint2.New(1))]);
            solutions.UpdateChemicals(solid!.Value);
            Assert.That(e.System<SharedContainerSystem>().Insert(ingredient, tray), Is.True);
            var active = e.AddComponent<ActiveMicrowaveComponent>(machine);
            active.Recipe = "CookChemThermalRecipeFixture";
            active.Portions = 1;
            active.CookTimeRemaining = 0;
            e.System<MicrowaveSystem>().Update(0f);
            var result = e.EntityQuery<MetaDataComponent>().Single(m =>
                m.EntityPrototype?.ID == "CookChemThermalDishFixture");
            Assert.That(solutions.TryGetSolution(result.Owner, "food", out _, out var dish), Is.True);
            Assert.That(dish!.GetReagentQuantity(raw).Value, Is.EqualTo(heated ? 0 : 300));
            Assert.That(dish.GetReagentQuantity(protein).Value, Is.EqualTo(heated ? 500 : 400));
            Assert.That(dish.GetReagentQuantity(egg).Value, Is.EqualTo(heated ? 0 : 100));
            Assert.That(dish.GetReagentQuantity(cookedEgg).Value, Is.EqualTo(100));
            Assert.That(dish.GetReagentQuantity(ash).Value, Is.EqualTo(100));
            Assert.That(dish.MaxVolume, Is.GreaterThanOrEqualTo(dish.Volume));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(4000, 4000)]
    [TestCase(4000, 3203)]
    [TestCase(9603, 9603)]
    public async Task KnifeSlicingPreservesEveryReagentAndDoesNotMintInjectionCapacity(int capacityCents, int volumeCents)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var knife = e.SpawnEntity("KitchenKnife", map.GridCoords);
            e.System<Content.Shared.Tag.TagSystem>().TryAddTag(user, "InstantDoAfters");
            Assert.That(e.System<Content.Shared.Hands.EntitySystems.SharedHandsSystem>().TryPickupAnyHand(user, knife), Is.True);
            var pizza = e.SpawnEntity("FoodPizzaMargherita", map.GridCoords);
            Assert.That(solutions.TryGetSolution(pizza, "food", out var holder, out var food), Is.True);
            var nutriment = new ReagentId("Nutriment", null);
            var vitamin = new ReagentId("Vitamin", null);
            food!.MaxVolume = FixedPoint2.FromCents(capacityCents);
            food.SetContents([new(nutriment, FixedPoint2.FromCents(volumeCents - 19)),
                new(vitamin, FixedPoint2.FromCents(19))]);
            solutions.UpdateChemicals(holder!.Value);

            // Use the ordinary knife interaction and the server's real completed do-after.
            var cutting = new Content.Shared.Interaction.InteractUsingEvent(user, knife, pizza, map.GridCoords);
            e.EventBus.RaiseLocalEvent(pizza, cutting);
            Assert.That(e.IsQueuedForDeletion(pizza), Is.True);
            var slices = e.EntityQuery<MetaDataComponent>().Where(m => m.EntityPrototype?.ID == "FoodPizzaMargheritaSlice").ToArray();
            Assert.That(slices, Has.Length.EqualTo(8));
            var totalNutriment = 0;
            var totalVitamin = 0;
            var headroom = 0;
            foreach (var slice in slices)
            {
                Assert.That(solutions.TryGetSolution(slice.Owner, "food", out _, out var part), Is.True);
                totalNutriment += part!.GetReagentQuantity(nutriment).Value;
                totalVitamin += part.GetReagentQuantity(vitamin).Value;
                headroom += part.AvailableVolume.Value;
            }
            Assert.That(totalNutriment, Is.EqualTo(volumeCents - 19));
            Assert.That(totalVitamin, Is.EqualTo(19));
            Assert.That(headroom, Is.EqualTo(capacityCents - volumeCents));
        });
        await pair.CleanReturnAsync();
    }
}
