using System.Linq;
using System.Threading.Tasks;
using Content.Server.Construction;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Chemistry.Reaction;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction.Events;
using Content.Shared.Kitchen;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class CoffeeProcessChemistryTests
{
    [TestPrototypes]
    private const string ImmediateGrinder = @"
- type: entity
  id: DLCoffeeProcessImmediateGrinder
  parent: KitchenReagentGrinder
  components:
  - type: ReagentGrinder
    workTime: 0
";

    [TestCase("FoodCoffee", -1, 0, 100, 100, 0)]
    [TestCase("DLFoodHyperzineCoffee", -1, 60, 100, 100, 0)]
    [TestCase("DLFoodHyperzineCoffee", 150, 150, 400, 0, 200)]
    [TestCase("DLFoodHyperzineCoffee", 20, 20, 100, 100, 0)]
    [TestCase("DLFoodHyperzineCoffee", 0, 0, 100, 100, 0)]
    [TestCase("harvest", -1, 60, 131, 120, 0)]
    public async Task CoffeePreservesOnlyHarvestDifferencesThroughoutProcessing(string source, int adjustedHyperzine,
        int expectedHyperzine, int rawNutrient, int rawTheobromine, int expectedAsh)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var construction = e.System<ConstructionSystem>();
            // Same UseInHand event as on a player, but no body that might start eating.
            var user = e.SpawnAttachedTo(null, map.GridCoords);
            EntityUid berry;
            if (source == "harvest")
            {
                var plant = e.SpawnAttachedTo("DLHyperzineCoffeePlants", map.GridCoords);
                e.System<BotanySystem>().SpawnProduce(plant, map.GridCoords, 1);
                berry = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == "DLHyperzineCoffeePlants").Owner;
            }
            else
                berry = e.SpawnAttachedTo(source, map.GridCoords);
            var nutrient = new ReagentId("Nutriment", null);
            var theobromine = new ReagentId("Theobromine", null);
            var hyperzine = new ReagentId("Stimulants", null);
            var ash = new ReagentId("Ash", null);
            var coffee = new ReagentId("CoffeeGrounds", null);

            Solution GetFood(EntityUid uid)
            {
                Assert.That(solutions.TryGetSolution(uid, "food", out _, out var solution), Is.True);
                return solution!;
            }

            EntityUid OnlyItem(string id) =>
                e.EntityQuery<MetaDataComponent>().Single(m => m.EntityPrototype?.ID == id).Owner;

            if (adjustedHyperzine >= 0)
            {
                Assert.That(solutions.TryGetSolution(berry, "food", out var handle, out var actual), Is.True);
                if (adjustedHyperzine == 150)
                {
                    actual!.SetContents([
                        new(nutrient, FixedPoint2.New(5)),
                        new(hyperzine, FixedPoint2.FromCents(150)),
                        new(ash, FixedPoint2.New(2))
                    ]);
                    solutions.UpdateChemicals(handle!.Value);
                }
                else
                {
                    // A consumed/removed part of the special reagent must never
                    // be regenerated from its stock or species recipe.
                    Assert.That(solutions.RemoveReagent(handle!.Value, hyperzine,
                        FixedPoint2.FromCents(60 - adjustedHyperzine)), Is.True);
                }
            }
            Assert.That(GetFood(berry).GetReagentQuantity(hyperzine).Value, Is.EqualTo(expectedHyperzine));

            e.EventBus.RaiseLocalEvent(berry, new UseInHandEvent(user));
            Assert.That(e.IsQueuedForDeletion(berry), Is.True);
            var beans = OnlyItem("FoodCoffeeBeansRaw");
            var raw = GetFood(beans);
            Assert.That(raw.GetReagentQuantity(nutrient).Value, Is.EqualTo(rawNutrient));
            Assert.That(raw.GetReagentQuantity(theobromine).Value, Is.EqualTo(rawTheobromine));
            Assert.That(raw.GetReagentQuantity(hyperzine).Value, Is.EqualTo(expectedHyperzine));
            Assert.That(raw.GetReagentQuantity(ash).Value, Is.EqualTo(expectedAsh));
            Assert.That(raw.Volume.Value, Is.EqualTo(rawNutrient + rawTheobromine + expectedHyperzine + expectedAsh));
            Assert.That(raw.MaxVolume, Is.GreaterThanOrEqualTo(raw.Volume));

            var roastNutrient = System.Math.Max(0, rawNutrient - 100);
            var roastTheobromine = System.Math.Max(0, rawTheobromine - 100);
            var roastVolume = 500 + roastNutrient + roastTheobromine + expectedHyperzine + expectedAsh;
            foreach (var (node, id) in new[]
            {
                ("light roasted coffee", "FoodCoffeeBeansRoastedLight"),
                ("medium roasted coffee", "FoodCoffeeBeansRoastedMedium"),
                ("dark roasted coffee", "FoodCoffeeBeansRoastedDark")
            })
            {
                Assert.That(construction.ChangeNode(beans, null, node), Is.True);
                Assert.That(e.IsQueuedForDeletion(beans), Is.True);
                beans = OnlyItem(id);
                var roast = GetFood(beans);
                Assert.That(roast.GetReagentQuantity(coffee).Value, Is.EqualTo(500), "Native coffee yield must stay unchanged.");
                Assert.That(roast.GetReagentQuantity(theobromine).Value, Is.EqualTo(roastTheobromine), "Native roasting transforms the ordinary base, not the excess.");
                Assert.That(roast.GetReagentQuantity(nutrient).Value, Is.EqualTo(roastNutrient));
                Assert.That(roast.GetReagentQuantity(hyperzine).Value, Is.EqualTo(expectedHyperzine), "Never lose or multiply the actual hyperzine.");
                Assert.That(roast.GetReagentQuantity(ash).Value, Is.EqualTo(expectedAsh), "Never silently purify mutations.");
                Assert.That(roast.Volume.Value, Is.EqualTo(roastVolume));
                Assert.That(roast.MaxVolume, Is.GreaterThanOrEqualTo(roast.Volume));
            }

            // Use the actual grinder program, not a fabricated grounds solution.
            var grinder = e.SpawnAttachedTo("DLCoffeeProcessImmediateGrinder", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(grinder).NeedsPower = false;
            e.GetComponent<ApcPowerReceiverComponent>(grinder).Powered = true;
            var slots = e.System<ItemSlotsSystem>();
            var beaker = slots.GetItemOrNull(grinder, SharedReagentGrinder.BeakerSlotId) ??
                         e.SpawnAttachedTo("Beaker", map.GridCoords);
            if (slots.GetItemOrNull(grinder, SharedReagentGrinder.BeakerSlotId) == null)
                Assert.That(slots.TryInsert(grinder, SharedReagentGrinder.BeakerSlotId, beaker, null), Is.True);
            var containers = e.System<SharedContainerSystem>();
            var chamber = containers.EnsureContainer<Container>(grinder, SharedReagentGrinder.InputContainerId);
            Assert.That(containers.Insert(beans, chamber), Is.True);
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Grind));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.True);
            e.System<ReagentGrinderSystem>().Update(0f);
            Assert.That(e.IsQueuedForDeletion(beans), Is.True);
            Assert.That(solutions.TryGetFitsInDispenser(beaker, out var holder, out var grounds), Is.True);
            Assert.That(grounds!.Volume.Value, Is.EqualTo(roastVolume));
            Assert.That(grounds.GetReagentQuantity(coffee).Value, Is.EqualTo(500));
            Assert.That(grounds.GetReagentQuantity(hyperzine).Value, Is.EqualTo(expectedHyperzine));
            Assert.That(grounds.GetReagentQuantity(ash).Value, Is.EqualTo(expectedAsh));

            // Native coffee brewing requires 3 water per ground at >=353K and Stir.
            Assert.That(solutions.TryAddReagent(holder!.Value, "Water", FixedPoint2.New(15)), Is.True);
            solutions.SetTemperature(holder.Value, 360f);
            var spoon = e.SpawnAttachedTo("BarSpoon", map.GridCoords);
            solutions.UpdateChemicals(holder.Value, true, e.GetComponent<ReactionMixerComponent>(spoon));
            Assert.That(grounds.GetReagentQuantity(coffee).Value, Is.Zero);
            Assert.That(grounds.GetReagentQuantity(new ReagentId("Coffee", null)).Value, Is.EqualTo(2000));
            Assert.That(grounds.GetReagentQuantity(hyperzine).Value, Is.EqualTo(expectedHyperzine));
            Assert.That(grounds.GetReagentQuantity(ash).Value, Is.EqualTo(expectedAsh));
            Assert.That(grounds.GetReagentQuantity(nutrient).Value, Is.EqualTo(roastNutrient));
            Assert.That(grounds.GetReagentQuantity(theobromine).Value, Is.EqualTo(roastTheobromine));
            Assert.That(grounds.Volume.Value, Is.EqualTo(roastVolume + 1500));
        });
        await pair.CleanReturnAsync();
    }
}
