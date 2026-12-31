using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class ManualMealChemistryTests : InteractionTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: constructionGraph
  id: DelayedMealAssemblyFixture
  start: start
  graph:
  - node: start
    edges:
    - to: assembled
      steps:
      - tag: NFHotdog
        name: construction-graph-tag-hotdog
        prepareMeal: true
        doAfter: 1
  - node: assembled
    entity: FoodMealHotdog

- type: entity
  parent: FoodBreadBun
  id: DelayedMealBunFixture
  components:
  - type: Construction
    graph: DelayedMealAssemblyFixture
    node: start
";

    // The real production graph, initiated with a held sausage and an ordinary use click.
    // The expected chemistry is the stock dish plus the net deviations paid by both inputs.
    [TestCase(0, 800, 500, 0, 500)]     // stock: 13/18, no duplicated bread or sausage
    [TestCase(1, 800, 500, 534, 0)]     // filled both: all 5.34u survive, cannot be filled again
    [TestCase(2, 600, 400, 634, 50)]    // modified foods and only half a unit of real headroom left
    public async Task HotdogUsesBothInputsOnce(int variant, int nutriment, int flavor, int water, int free)
    {
        var bun = await SpawnTarget("FoodBreadBun");
        var sausage = await PlaceInHands("FoodMeatSausage");
        var bunUid = ToServer(bun);
        var sausageUid = ToServer(sausage);
        await Server.WaitAssertion(() =>
        {
            var system = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(system.TryGetSolution(bunUid, "food", out var breadEnt, out var bread), Is.True);
            Assert.That(system.TryGetSolution(sausageUid, "food", out var meatEnt, out var meat), Is.True);
            if (variant == 2)
            {
                bread!.RemoveReagent("Nutriment", 2);
                meat!.RemoveReagent("Flavorol", 1);
                // A previously processed ingredient with a smaller injection budget.
                meat.MaxVolume = meat.Volume + FixedPoint2.FromCents(150);
                system.UpdateChemicals(breadEnt!.Value);
                system.UpdateChemicals(meatEnt!.Value);
            }
            if (variant != 0)
            {
                Assert.That(system.TryAddReagent(breadEnt!.Value, "Water", bread!.AvailableVolume), Is.True);
                var dose = variant == 1 ? meat!.AvailableVolume : FixedPoint2.New(1);
                Assert.That(system.TryAddReagent(meatEnt!.Value, "Water", dose), Is.True);
            }
        });

        await UseBun(bun);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(bunUid), Is.False);
            Assert.That(SEntMan.EntityExists(sausageUid), Is.False);
            var result = Hotdogs().Single();
            var system = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(system.TryGetSolution(result, "food", out var entity, out var dish), Is.True);
            Assert.That(dish!.GetTotalPrototypeQuantity("Nutriment").Value, Is.EqualTo(nutriment));
            Assert.That(dish.GetTotalPrototypeQuantity("Flavorol").Value, Is.EqualTo(flavor));
            Assert.That(dish.GetTotalPrototypeQuantity("Water").Value, Is.EqualTo(water));
            Assert.That(dish.Volume.Value, Is.EqualTo(nutriment + flavor + water), "Unexpected stock or byproduct.");
            Assert.That(dish.AvailableVolume.Value, Is.EqualTo(free));
            system.TryAddReagent(entity!.Value, "Water", 10, out var accepted);
            Assert.That(accepted.Value, Is.EqualTo(free), "Only the remaining budget can be filled.");
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task InterruptedOrExpiredIngredientIsNotSpent(bool expire)
    {
        var bun = await SpawnTarget("DelayedMealBunFixture");
        var sausage = await PlaceInHands("FoodMeatSausage");
        await UseBun(bun);
        Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));

        if (expire)
        {
            await Server.WaitPost(() => SEntMan.EnsureComponent<ExpiredFoodComponent>(ToServer(sausage)));
            await AwaitDoAfters();
        }
        else
            await CancelDoAfters();

        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Hotdogs(), Is.Empty);
            Assert.That(SEntMan.EntityExists(ToServer(bun)), Is.True);
            Assert.That(Hands.ActiveHandEntity, Is.EqualTo(ToServer(sausage)));
        });
    }

    private async Task UseBun(NetEntity bun)
    {
        Target = bun;
        await PressKey(EngineKeyFunctions.Use, coordinates: TargetCoords, cursorEntity: bun);
        await RunTicks(5);
    }

    private EntityUid[] Hotdogs() => SEntMan.EntityQuery<MetaDataComponent, TransformComponent>()
        .Where(pair => pair.Item2.MapID == MapId && pair.Item1.EntityPrototype?.ID == "FoodMealHotdog")
        .Select(pair => pair.Item1.Owner)
        .ToArray();
}
