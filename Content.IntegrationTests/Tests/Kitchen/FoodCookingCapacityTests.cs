using System.Linq;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class FoodCookingCapacityTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: CookCapacityPotatoFixture
  parent: FoodPotato

- type: entity
  id: CookCapacityResultFixture
  parent: FoodBreadBun
  components:
  - type: SolutionContainerManager
    solutions:
      food:
        maxVol: 100

- type: microwaveMealRecipe
  id: CookCapacitySplitFixture
  result: CookCapacityResultFixture
  resultCount: 3
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  time: 5
  solids:
    CookCapacityPotatoFixture: 1
";

    [TestCase(0)]
    [TestCase(100)]
    public async Task FilledHarvestedPotatoDoesNotGainNewRoomInFries(int unusedCents)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var machine = e.SpawnEntity("KitchenElectricRange", map.GridCoords);
            var component = e.GetComponent<MicrowaveComponent>(machine);
            var power = e.GetComponent<ApcPowerReceiverComponent>(machine);
            power.NeedsPower = false;
            power.Powered = true;

            var plant = e.SpawnEntity("PotatoPlants", map.GridCoords);
            e.System<BotanySystem>().SpawnProduce(plant, map.GridCoords, 1);
            var potato = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == "PotatoPlants").Owner;
            Assert.That(solutions.TryGetInjectableSolution(potato, out var food, out var fresh), Is.True);
            var marker = new ReagentId("Ash", null);
            var paid = fresh!.AvailableVolume - FixedPoint2.FromCents(unusedCents);
            Assert.That(paid, Is.GreaterThan(FixedPoint2.Zero));
            var additive = new Solution();
            additive.AddReagent(marker, paid);
            Assert.That(solutions.TryTransferSolution(food!.Value, additive, paid), Is.True);
            Assert.That(fresh.AvailableVolume.Value, Is.EqualTo(unusedCents));
            var salt = new ReagentId("TableSalt", null);
            var beaker = e.SpawnEntity("Beaker", map.GridCoords);
            Assert.That(solutions.TryGetDrainableSolution(beaker, out var liquid, out var contents), Is.True);
            contents!.AddReagent(salt, FixedPoint2.New(5));
            solutions.UpdateChemicals(liquid!.Value);
            var containers = e.System<SharedContainerSystem>();
            Assert.That(containers.Insert(potato, component.Storage), Is.True);
            Assert.That(containers.Insert(beaker, component.Storage), Is.True);
            component.CurrentCookTimerTime = 15;
            var machineSystem = e.System<MicrowaveSystem>();
            machineSystem.Wzhzhzh(machine, component, null);
            Assert.That(e.TryGetComponent<ActiveMicrowaveComponent>(machine, out var active), Is.True);
            Assert.That(active!.Recipe?.Id, Is.EqualTo("RecipeFries"));
            active.CookTimeRemaining = 0;
            machineSystem.Update(0f);
            var dish = e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == "FoodMealFries").Owner;
            Assert.That(solutions.TryGetInjectableSolution(dish, out var cooked, out var fries), Is.True);
            Assert.That(fries!.GetReagentQuantity(marker), Is.EqualTo(paid));
            Assert.That(contents.GetReagentQuantity(salt), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(fries.AvailableVolume.Value, Is.EqualTo(unusedCents));
            additive.AddReagent(marker, FixedPoint2.New(5));
            solutions.TryTransferSolution(cooked!.Value, additive, FixedPoint2.New(5));
            Assert.That(fries.GetReagentQuantity(marker), Is.EqualTo(paid + FixedPoint2.FromCents(unusedCents)));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task SharedRoomIsNotDuplicatedAndPlainDoughKeepsNormalBunCapacity(bool multi)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var machine = e.SpawnEntity("KitchenElectricRange", map.GridCoords);
            var component = e.GetComponent<MicrowaveComponent>(machine);
            var solid = e.SpawnEntity(multi ? "CookCapacityPotatoFixture" : "FoodDoughSlice", map.GridCoords);
            var output = multi ? "CookCapacityResultFixture" : "FoodBreadBun";
            var stock = e.SpawnEntity(output, map.GridCoords);
            Assert.That(solutions.TryGetSolution(stock, "food", out _, out var native), Is.True);
            Assert.That(solutions.TryGetSolution(solid, "food", out var holder, out var food), Is.True);
            if (multi)
            {
                food!.MaxVolume = food.Volume + FixedPoint2.FromCents(101);
                solutions.UpdateChemicals(holder!.Value);
            }
            else
            {
                Assert.That(solutions.TryGetInjectableSolution(solid, out _, out _), Is.False);
                Assert.That(solutions.TryGetRefillableSolution(solid, out _, out _), Is.False);
            }

            Assert.That(e.System<SharedContainerSystem>().Insert(solid, component.Storage), Is.True);
            var active = e.AddComponent<ActiveMicrowaveComponent>(machine);
            active.Recipe = multi ? "CookCapacitySplitFixture" : "RecipeBun";
            active.Portions = 1;
            active.CookTimeRemaining = 0;
            e.System<MicrowaveSystem>().Update(0f);
            var result = e.EntityQuery<MetaDataComponent>().Where(m => m.Owner != stock && m.EntityPrototype?.ID == output)
                .Select(m => { Assert.That(solutions.TryGetSolution(m.Owner, "food", out _, out var s), Is.True); return s!; }).ToArray();
            Assert.That(result, Has.Length.EqualTo(multi ? 3 : 1));
            if (multi)
                Assert.That(result.Select(s => s.AvailableVolume.Value).Order(), Is.EqualTo(new[] { 33, 34, 34 }));
            else
            {
                Assert.That(result[0].MaxVolume, Is.EqualTo(native!.MaxVolume));
                Assert.That(result[0].AvailableVolume, Is.GreaterThan(FixedPoint2.Zero));
            }
        });
        await pair.CleanReturnAsync();
    }
}
