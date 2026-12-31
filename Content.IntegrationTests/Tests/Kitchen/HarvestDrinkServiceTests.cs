using System.Linq;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class HarvestDrinkServiceTests
{
    [TestPrototypes]
    private const string ImmediateGrinder = @"
- type: entity
  id: DLHarvestServiceImmediateGrinder
  parent: KitchenReagentGrinder
  components:
  - type: ReagentGrinder
    workTime: 0
";

    [Test]
    public async Task ShuttleGrinderCanTurnActualBananaOatAndGroundAppleHarvestIntoOneDrink()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var botany = e.System<BotanySystem>();
            EntityUid Harvest(string species)
            {
                var plant = e.SpawnEntity(species, map.GridCoords);
                botany.SpawnProduce(plant, map.GridCoords, 1);
                return e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == species).Owner;
            }
            var banana = Harvest("BananaPlants");
            var oat = Harvest("OatPlants");
            var apple = Harvest("ApplePlants");
            var nutrient = new ReagentId("Nutriment", null);
            var vitamin = new ReagentId("Vitamin", null);
            var bananaJuice = new ReagentId("JuiceBanana", null);
            var oatMilk = new ReagentId("MilkOat", null);
            var smoothie = new ReagentId("DLHarvestOatBananaSmoothie", null);
            Assert.That(solutions.TryGetSolution(apple, "food", out _, out var fruit), Is.True);
            var actualNutrition = fruit!.GetReagentQuantity(nutrient);
            var actualVitamin = fruit.GetReagentQuantity(vitamin);
            Assert.That(actualNutrition, Is.GreaterThanOrEqualTo(FixedPoint2.New(2)));
            Assert.That(actualVitamin, Is.GreaterThan(FixedPoint2.Zero));

            var slots = e.System<ItemSlotsSystem>();
            var containers = e.System<SharedContainerSystem>();
            EntityUid Prepare(GrinderProgram program, params EntityUid[] produce)
            {
                var grinder = e.SpawnEntity("DLHarvestServiceImmediateGrinder", map.GridCoords);
                var power = e.GetComponent<ApcPowerReceiverComponent>(grinder);
                power.NeedsPower = false;
                power.Powered = true;
                var beaker = slots.GetItemOrNull(grinder, SharedReagentGrinder.BeakerSlotId);
                if (beaker is null)
                {
                    beaker = e.SpawnEntity("Beaker", map.GridCoords);
                    Assert.That(slots.TryInsert(grinder, SharedReagentGrinder.BeakerSlotId, beaker.Value, null), Is.True);
                }
                var chamber = containers.EnsureContainer<Container>(grinder, SharedReagentGrinder.InputContainerId);
                foreach (var item in produce)
                    Assert.That(containers.Insert(item, chamber), Is.True);
                e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(program));
                Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.True);
                return beaker.Value;
            }

            var juiceBeaker = Prepare(GrinderProgram.Juice, banana, oat);
            var pulpBeaker = Prepare(GrinderProgram.Grind, apple);
            e.System<ReagentGrinderSystem>().Update(0f);
            Assert.That(e.IsQueuedForDeletion(banana), Is.True);
            Assert.That(e.IsQueuedForDeletion(oat), Is.True);
            Assert.That(e.IsQueuedForDeletion(apple), Is.True);

            Assert.That(solutions.TryGetFitsInDispenser(juiceBeaker, out var drinkHolder, out var drink), Is.True);
            Assert.That(solutions.TryGetFitsInDispenser(pulpBeaker, out _, out var pulp), Is.True);
            Assert.That(drink!.GetReagentQuantity(bananaJuice), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(drink.GetReagentQuantity(oatMilk), Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(drink.GetReagentQuantity(smoothie), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(pulp!.GetReagentQuantity(nutrient), Is.EqualTo(actualNutrition));
            Assert.That(pulp.GetReagentQuantity(vitamin), Is.EqualTo(actualVitamin));
            var paidVolume = drink.Volume + pulp.Volume;

            // Pour the actual paid pulp into the juice, using ordinary solution
            // transfer: the recipe uses no chem dispenser, extra container or heat.
            Assert.That(solutions.TryTransferSolution(drinkHolder!.Value, pulp, pulp.Volume), Is.True);
            Assert.That(pulp.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(drink.GetReagentQuantity(smoothie), Is.GreaterThanOrEqualTo(FixedPoint2.New(10)));
            Assert.That(drink.GetReagentQuantity(vitamin), Is.EqualTo(actualVitamin));
            Assert.That(drink.Volume, Is.EqualTo(paidVolume));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MixedHarvestCanBeJuicedThenGroundWithoutHandSortingOrDeletingIncompatibleCrop()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var grinder = EntityUid.Invalid;
        var wheat = EntityUid.Invalid;
        var apple = EntityUid.Invalid;
        var firstBeaker = EntityUid.Invalid;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            grinder = e.SpawnEntity("DLHarvestServiceImmediateGrinder", map.GridCoords);
            var power = e.GetComponent<ApcPowerReceiverComponent>(grinder);
            power.NeedsPower = false;
            power.Powered = true;
            var slots = e.System<ItemSlotsSystem>();
            firstBeaker = slots.GetItemOrNull(grinder, SharedReagentGrinder.BeakerSlotId) ??
                          e.SpawnEntity("Beaker", map.GridCoords);
            if (slots.GetItemOrNull(grinder, SharedReagentGrinder.BeakerSlotId) == null)
                Assert.That(slots.TryInsert(grinder, SharedReagentGrinder.BeakerSlotId, firstBeaker, null), Is.True);

            // An ordinary mixed harvested bag: a juiceable apple and a grind-only
            // bushel. Native loading places both items in this chamber.
            apple = e.SpawnEntity("FoodApple", map.GridCoords);
            wheat = e.SpawnEntity("WheatBushel", map.GridCoords);
            var chamber = e.System<SharedContainerSystem>().EnsureContainer<Container>(grinder, SharedReagentGrinder.InputContainerId);
            Assert.That(e.System<SharedContainerSystem>().Insert(apple, chamber), Is.True);
            Assert.That(e.System<SharedContainerSystem>().Insert(wheat, chamber), Is.True);
            var ui = e.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetUiState<ReagentGrinderInterfaceState>(grinder, ReagentGrinderUiKey.Key, out var state), Is.True);
            Assert.That(state!.CanJuice, Is.True, "One grind-only crop must not disable the juice button.");
            Assert.That(state.CanGrind, Is.True);
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Juice));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.True);
            e.System<ReagentGrinderSystem>().Update(0f);

            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetFitsInDispenser(firstBeaker, out _, out var juice), Is.True);
            Assert.That(juice!.Volume, Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(juice.GetReagentQuantity(new ReagentId("JuiceApple", null)), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(e.IsQueuedForDeletion(apple), Is.True);
            Assert.That(e.IsQueuedForDeletion(wheat), Is.False);
            Assert.That(chamber.ContainedEntities, Does.Contain(wheat));
            Assert.That(solutions.TryGetSolution(wheat, "food", out _, out var grain), Is.True);
            Assert.That(grain!.GetReagentQuantity(new ReagentId("Flour", null)), Is.EqualTo(FixedPoint2.New(10)));
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var ui = e.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetUiState<ReagentGrinderInterfaceState>(grinder, ReagentGrinderUiKey.Key, out var state), Is.True);
            Assert.That(state!.CanJuice, Is.False, "The remaining grain alone cannot produce juice.");
            Assert.That(state.CanGrind, Is.True);
            var solutions = e.System<SharedSolutionContainerSystem>();

            // The UI's false flag is also enforced on the server if a client
            // sends an incompatible request anyway. Nothing is paid or created.
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Juice));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.False);
            e.System<ReagentGrinderSystem>().Update(0f);
            Assert.That(e.IsQueuedForDeletion(wheat), Is.False);
            Assert.That(solutions.TryGetFitsInDispenser(firstBeaker, out _, out var unchangedJuice), Is.True);
            Assert.That(unchangedJuice!.Volume, Is.EqualTo(FixedPoint2.New(10)));

            // Change the beaker to keep the actual apple juice separate from flour.
            var slots = e.System<ItemSlotsSystem>();
            Assert.That(slots.TryEject(grinder, SharedReagentGrinder.BeakerSlotId, null, out var removed), Is.True);
            Assert.That(removed, Is.EqualTo(firstBeaker));
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Grind));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.False, "A receiving container is still required.");
            Assert.That(e.IsQueuedForDeletion(wheat), Is.False);
            var flourBeaker = e.SpawnEntity("Beaker", map.GridCoords);
            Assert.That(slots.TryInsert(grinder, SharedReagentGrinder.BeakerSlotId, flourBeaker, null), Is.True);

            var power = e.GetComponent<ApcPowerReceiverComponent>(grinder);
            power.Powered = false;
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Grind));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.False, "A powered machine is still required.");
            Assert.That(e.IsQueuedForDeletion(wheat), Is.False);
            power.Powered = true;
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Grind));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.True);
            e.System<ReagentGrinderSystem>().Update(0f);

            Assert.That(solutions.TryGetFitsInDispenser(flourBeaker, out _, out var flour), Is.True);
            Assert.That(flour!.Volume, Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(flour.GetReagentQuantity(new ReagentId("Flour", null)), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(e.IsQueuedForDeletion(wheat), Is.True);
            Assert.That(solutions.TryGetFitsInDispenser(firstBeaker, out _, out var savedJuice), Is.True);
            Assert.That(savedJuice!.Volume, Is.EqualTo(FixedPoint2.New(10)));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(100, 500)]
    [TestCase(200, 1000)]
    public async Task DrinkMixConservesPaidJuiceMilkAndNutrientsEvenInSmallBatches(int nutrientCents, int resultCents)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var beaker = e.SpawnEntity("Beaker", map.GridCoords);
            Assert.That(solutions.TryGetDrainableSolution(beaker, out var holder, out var drink), Is.True);
            var juice = new ReagentId("JuiceBanana", null);
            var milk = new ReagentId("MilkOat", null);
            var nutrient = new ReagentId("Nutriment", null);
            var smoothie = new ReagentId("DLHarvestOatBananaSmoothie", null);
            drink!.SetContents([new(juice, FixedPoint2.New(5)), new(milk, FixedPoint2.New(3)),
                new(nutrient, FixedPoint2.FromCents(nutrientCents))]);
            var paid = drink.Volume;
            solutions.UpdateChemicals(holder!.Value);
            Assert.That(drink.GetReagentQuantity(smoothie).Value, Is.EqualTo(resultCents));
            Assert.That(drink.GetReagentQuantity(nutrient), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(drink.GetReagentQuantity(juice).Value, Is.EqualTo(500 - resultCents / 2));
            Assert.That(drink.GetReagentQuantity(milk).Value, Is.EqualTo(300 - resultCents * 3 / 10));
            Assert.That(drink.Volume, Is.EqualTo(paid));
        });
        await pair.CleanReturnAsync();
    }
}
