using System.Linq;
using Content.Server.Botany.Systems;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Kitchen.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Tag;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class KillerTomatoMeatFreshnessTests
{
    // Test-only thermal recipe exercises the ordinary recipe settlement path.
    // The existing stock tomato cutlet has no dedicated oven recipe; no new
    // production culinary recipe is introduced for this freshness regression.
    [TestPrototypes]
    private const string Recipe = @"
- type: microwaveMealRecipe
  id: DLGrownTomatoMeatFreshnessFixture
  name: prototype-text-microwaveMealRecipe-RecipeBun-name-67d7ac9995
  result: FoodMeatCutletCooked
  time: 5
  recipeType: Oven
  solids:
    FoodMeatTomatoCutlet: 1
";

    private static EntityUid GrowKillerTomato(IEntityManager e, EntityCoordinates coordinates)
    {
        var plant = e.SpawnEntity("KillerTomatoPlants", coordinates);
        e.System<BotanySystem>().SpawnProduce(plant, coordinates, 1);
        var produce = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == "KillerTomatoPlants");
        Assert.That(produce.PlantData, Is.Not.Null);
        Assert.That(e.GetComponent<TransformComponent>(produce.PlantData!.Value).ParentUid, Is.EqualTo(produce.Owner));
        return produce.Owner;
    }

    private static (EntityUid User, EntityUid Knife) PrepareButcher(IEntityManager e, EntityCoordinates coordinates)
    {
        var user = e.SpawnEntity("MobHuman", coordinates);
        var knife = e.SpawnEntity("KitchenKnife", coordinates);
        e.System<TagSystem>().TryAddTag(user, "InstantDoAfters");
        Assert.That(e.System<SharedHandsSystem>().TryPickupAnyHand(user, knife), Is.True);
        return (user, knife);
    }

    private static void Butcher(IEntityManager e, EntityUid source, EntityUid user, EntityUid knife, EntityCoordinates coordinates)
    {
        // Establish a dead test creature without simultaneously crossing its
        // destructible threshold; the actual standard knife event creates meat.
        e.System<MobStateSystem>().ChangeMobState(source, MobState.Dead);
        var cut = new AfterInteractEvent(user, knife, source, coordinates, true);
        e.EventBus.RaiseLocalEvent(knife, cut);
        Assert.That(cut.Handled, Is.True);
    }

    private static EntityUid[] Meat(IEntityManager e) =>
        e.EntityQuery<MetaDataComponent>().Where(meta => meta.EntityPrototype?.ID == "FoodMeatTomato")
            .Select(meta => meta.Owner).ToArray();

    [TestCase(true, true, true)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, false, false)]
    public async Task OnlyGrownKillerTomatoMeatGetsFreshnessOnBothNativeSpawnPaths(bool grown, bool butcher, bool hasReserve)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var fresh = e.System<FoodFreshnessSystem>();
            var source = grown ? GrowKillerTomato(e, map.GridCoords) : e.SpawnEntity("MobTomatoKiller", map.GridCoords);
            var paidFang = FixedPoint2.Zero;
            if (grown)
            {
                if (hasReserve)
                {
                    paidFang = FixedPoint2.FromCents(e.GetComponent<RareHarvestReserveComponent>(source).Cents);
                    Assert.That(paidFang.Value, Is.Positive);
                }
                else
                {
                    // Exercise a genuine harvested source whose rare reserve is
                    // absent. Freshness must not depend on the reserve component.
                    e.RemoveComponent<RareHarvestReserveComponent>(source);
                    Assert.That(e.HasComponent<RareHarvestReserveComponent>(source), Is.False);
                }
            }

            // Living harvested mobs must not enter the ordinary food timer.
            Assert.That(fresh.TryReadRemaining(source, out _), Is.False);
            if (butcher)
            {
                var butcherer = PrepareButcher(e, map.GridCoords);
                Butcher(e, source, butcherer.User, butcherer.Knife, map.GridCoords);
            }
            else
            {
                var blunt = pair.Server.ResolveDependency<IPrototypeManager>().Index<DamageTypePrototype>("Blunt");
                e.System<DamageableSystem>().TryChangeDamage(source, new DamageSpecifier(blunt, FixedPoint2.New(40)), true);
            }

            var meat = Meat(e);
            Assert.That(meat.Length, butcher ? Is.EqualTo(2) : Is.InRange(1, 2));
            var solutions = e.System<SharedSolutionContainerSystem>();
            var totalFang = FixedPoint2.Zero;
            foreach (var piece in meat)
            {
                Assert.That(e.HasComponent<ProduceComponent>(piece), Is.False, "Meat is not a seed-bearing plant product.");
                Assert.That(solutions.TryGetSolution(piece, "food", out _, out var solution), Is.True);
                totalFang += solution!.GetTotalPrototypeQuantity("DLFangsap");
            }
            // Freshness must not change the existing single paid Fang reserve.
            Assert.That(totalFang, Is.EqualTo(paidFang));
            foreach (var piece in meat)
            {
                Assert.That(fresh.TryReadRemaining(piece, out var remaining), Is.EqualTo(grown),
                    "Every genuine grown piece, not merely the one containing Fang, needs a freshness timer; ordinary NPC drops keep stock behavior.");
                if (grown)
                    Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(120)));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GrownMeatUsesColdStorageCarriesShorterSliceLifetimeRefreshesOnCookingAndActuallySpoils()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var toExpire = EntityUid.Invalid;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var fresh = e.System<FoodFreshnessSystem>();
            var source = GrowKillerTomato(e, map.GridCoords);
            var butcherer = PrepareButcher(e, map.GridCoords);
            Butcher(e, source, butcherer.User, butcherer.Knife, map.GridCoords);
            var meat = Meat(e);
            Assert.That(meat, Has.Length.EqualTo(2));
            toExpire = meat[0];
            var toSlice = meat[1];
            Assert.That(fresh.TryReadRemaining(toExpire, out var original), Is.True);
            Assert.That(original, Is.EqualTo(TimeSpan.FromMinutes(120)));

            var freezer = e.SpawnEntity("CrateFreezer", map.GridCoords);
            var containers = e.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(freezer, "entity_storage", out var cold), Is.True);
            Assert.That(containers.Insert(toExpire, cold!), Is.True);
            var coldTimer = e.GetComponent<FoodFreshnessTimerComponent>(toExpire);
            Assert.That(coldTimer.Cold, Is.True);
            coldTimer.LastSample -= TimeSpan.FromMinutes(30);
            Assert.That(fresh.TryReadRemaining(toExpire, out var remaining), Is.True);
            Assert.That(remaining, Is.EqualTo(original), "Cold storage pauses the grown meat timer.");
            Assert.That(containers.Remove(toExpire, cold!), Is.True);
            Assert.That(coldTimer.Cold, Is.False);
            coldTimer.LastSample -= TimeSpan.FromMinutes(15);
            Assert.That(fresh.TryReadRemaining(toExpire, out remaining), Is.True);
            Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(105)));

            // An almost old slab must not become three newly fresh 45-minute slices.
            e.GetComponent<FoodFreshnessTimerComponent>(toSlice).LastSample -= TimeSpan.FromMinutes(90);
            Assert.That(fresh.TryReadRemaining(toSlice, out remaining), Is.True);
            Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(30)));
            var slicing = new InteractUsingEvent(butcherer.User, butcherer.Knife, toSlice, map.GridCoords);
            e.EventBus.RaiseLocalEvent(toSlice, slicing);
            Assert.That(e.IsQueuedForDeletion(toSlice), Is.True);
            var slices = e.EntityQuery<MetaDataComponent>().Where(meta => meta.EntityPrototype?.ID == "FoodMeatTomatoCutlet").Select(meta => meta.Owner).ToArray();
            Assert.That(slices, Has.Length.EqualTo(3));
            foreach (var slice in slices)
            {
                Assert.That(fresh.TryReadRemaining(slice, out var cutLifetime), Is.True);
                Assert.That(cutLifetime, Is.EqualTo(TimeSpan.FromMinutes(30)));
            }

            var range = e.SpawnEntity("KitchenElectricRange", map.GridCoords);
            var power = e.GetComponent<ApcPowerReceiverComponent>(range);
            power.NeedsPower = false;
            power.Powered = true;
            var oven = e.GetComponent<MicrowaveComponent>(range);
            Assert.That(containers.Insert(slices[0], oven.Storage), Is.True);
            oven.CurrentCookTimerTime = 5;
            var kitchen = e.System<MicrowaveSystem>();
            kitchen.Wzhzhzh(range, oven, null);
            Assert.That(e.TryGetComponent<ActiveMicrowaveComponent>(range, out var active), Is.True);
            Assert.That(active!.Recipe?.Id, Is.EqualTo("DLGrownTomatoMeatFreshnessFixture"));
            active.CookTimeRemaining = 0;
            kitchen.Update(0f);
            var cooked = e.EntityQuery<MetaDataComponent>().Single(meta => meta.EntityPrototype?.ID == "FoodMeatCutletCooked").Owner;
            Assert.That(fresh.TryReadRemaining(cooked, out var cookedLifetime), Is.True);
            Assert.That(cookedLifetime, Is.EqualTo(TimeSpan.FromMinutes(120)));

            // Let the real periodic expiration system replace this slab. No
            // direct conversion/spawn of the expired prototype in the test.
            coldTimer.LastSample -= coldTimer.Remaining + TimeSpan.FromSeconds(1);
            Assert.That(fresh.CanUseIngredient(toExpire), Is.False);
        });
        await pair.RunTicksSync(120);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            Assert.That(e.EntityExists(toExpire), Is.False);
            var waste = e.EntityQuery<ExpiredFoodComponent>().Single();
            Assert.That(e.HasComponent<ProduceComponent>(waste.Owner), Is.False);
            Assert.That(e.System<SharedSolutionContainerSystem>().TryGetSolution(waste.Owner, "food", out _, out _), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
