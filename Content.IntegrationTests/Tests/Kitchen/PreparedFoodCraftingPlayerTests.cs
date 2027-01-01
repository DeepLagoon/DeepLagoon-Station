#nullable enable annotations

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Kitchen.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class PreparedFoodCraftingPlayerTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";
    private SharedSolutionContainerSystem Solutions => SEntMan.System<SharedSolutionContainerSystem>();
    private EntityCoordinates At(float x, float y) => new(MapData.Grid.Owner, new Vector2(x, y));
    private async Task Aim(NetEntity item)
    {
        Target = item;
        await Server.WaitAssertion(() => TargetCoords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(ToServer(item)).Coordinates));
        await RunTicks(5);
    }
    private async Task Click()
    {
        await PressKey(EngineKeyFunctions.Use, coordinates: TargetCoords, cursorEntity: Target);
        await RunTicks(5);
    }
    private FixedPoint2 Amount(NetEntity item, string reagent)
    {
        Assert.That(Solutions.TryGetSolution(ToServer(item), "food", out _, out var solution), Is.True);
        return solution!.GetTotalPrototypeQuantity(reagent);
    }
    private async Task<NetEntity> FilledBeaker(string id, int amount)
    {
        var beaker = await PlaceInHands("Beaker");
        await Server.WaitPost(() =>
        {
            Assert.That(Solutions.TryGetDrainableSolution(ToServer(beaker), out var solution, out _), Is.True);
            Assert.That(Solutions.TryAddReagent(solution!.Value, id, amount), Is.True);
        });
        await RunTicks(5);
        return beaker;
    }
    private async Task PourFlour(NetEntity item)
    {
        var flour = await FilledBeaker("Flour",15);
        await Aim(item);
        for (var i = 0; i < 3; i++)
            await Click();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Solutions.TryGetDrainableSolution(ToServer(flour), out _, out var left), Is.True);
            Assert.That(left!.Volume, Is.EqualTo(FixedPoint2.Zero), "All 15 flour was actually paid from the source beaker.");
        });
        await Drop();
    }

    [Test]
    public async Task PaidHarvestedCornWithFlourDoesNotCreateAnotherDishDuringCooking()
    {
        NetEntity corn = default, potato = default, bowl = default, device = default;
        await Server.WaitPost(() =>
        {
            for (var x = 0; x < 4; x++)
            for (var y = 0; y < 4; y++)
                MapMan.SetTile(MapData.Grid,new Vector2i(x,y),new Tile(TileMan[Plating].TileId));
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            Transform.SetCoordinates(SPlayer, At(0.5f,0.5f));
            var pos = At(1.5f,0.5f);
            var botany = SEntMan.System<BotanySystem>();
            foreach (var species in new[] {"CornPlants","PotatoPlants"})
            {
                var plant = SEntMan.SpawnAttachedTo(species,pos);
                botany.SpawnProduce(plant,pos,1);
            }
            var produce = SEntMan.EntityQueryEnumerator<ProduceComponent>();
            while (produce.MoveNext(out var harvest, out var product))
            {
                if (product.PlantProtoId?.Id == "CornPlants")
                    corn = SEntMan.GetNetEntity(harvest);
                else if (product.PlantProtoId?.Id == "PotatoPlants")
                    potato = SEntMan.GetNetEntity(harvest);
            }
            Assert.That(corn, Is.Not.EqualTo(default(NetEntity)));
            Assert.That(potato, Is.Not.EqualTo(default(NetEntity)));
            bowl = SEntMan.GetNetEntity(SEntMan.SpawnAttachedTo("FoodBowlBig",pos));
            device = SEntMan.GetNetEntity(SEntMan.SpawnAttachedTo("KitchenMicrowave",At(0.5f,1.5f)));
            SEntMan.System<PowerReceiverSystem>().SetNeedsPower(ToServer(device),false);
            Assert.That(Solutions.TryGetInjectableSolution(ToServer(corn), out _, out var fresh), Is.True);
            TestContext.Out.WriteLine($"Actual harvest corn has {fresh!.Volume} u / {fresh.MaxVolume} u, room={fresh.AvailableVolume}; cornmeal={fresh.GetTotalPrototypeQuantity("Cornmeal")}");
            Assert.That(fresh.AvailableVolume, Is.GreaterThanOrEqualTo(FixedPoint2.New(15)));
        });
        await RunSeconds(1);
        await PourFlour(corn);
        await Server.WaitAssertion(() => Assert.That(Amount(corn,"Flour"), Is.EqualTo(FixedPoint2.New(15))));
        foreach (var part in new[] { corn,potato,bowl })
        {
            await Pickup(part,deleteHeld:false);
            await Aim(device);
            await Click();
            await Server.WaitAssertion(() =>  Assert.That(SEntMan.GetComponent<MicrowaveComponent>(ToServer(device)).Storage.ContainedEntities, Does.Contain(ToServer(part))));
        }
        var water = await FilledBeaker("Water", 10);
        await Aim(device);
        await Click();
        await Server.WaitAssertion(() =>  Assert.That(SEntMan.GetComponent<MicrowaveComponent>(ToServer(device)).Storage.ContainedEntities, Does.Contain(ToServer(water))));
        await Activate(device);
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.IsUiOpen(ToClient(device), MicrowaveUiKey.Key), Is.True);
            CUiSys.ClientSendUiMessage(ToClient(device),MicrowaveUiKey.Key,new MicrowaveSelectCookTimeMessage(2,10));
            CUiSys.ClientSendUiMessage(ToClient(device),MicrowaveUiKey.Key,new MicrowaveStartCookMessage());
        });
        await RunTicks(10);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.TryGetComponent<ActiveMicrowaveComponent>(ToServer(device),out var active),Is.True);
            Assert.That(active!.Recipe?.Id, Is.EqualTo("DLRecipeCornPotatoChowder"));
            Assert.That(active.Portions, Is.EqualTo(1));
        });
        await RunSeconds(12);
        await Server.WaitAssertion(() =>
        {
            var dishes = new List<EntityUid>();
            var foods = SEntMan.EntityQueryEnumerator<MetaDataComponent>();
            while (foods.MoveNext(out var food, out var metadata))
            {
                if (metadata.EntityPrototype?.ID == "DLFoodCornPotatoChowder")
                    dishes.Add(food);
            }
            var dish = dishes.Single();
            Assert.That(Solutions.TryGetSolution(dish,"food",out _,out var result),Is.True);
            var dough = SEntMan.EntityQuery<MetaDataComponent>().Count(m=> m.EntityPrototype?.ID == "FoodDough");
            TestContext.Out.WriteLine($"Cooked result retains flour={result!.GetTotalPrototypeQuantity("Flour")}u water={result.GetTotalPrototypeQuantity("Water")}u; additional ordinary dough={dough}");
            Assert.Multiple(() =>
            {
                Assert.That(dough,Is.Zero,"One paid soup recipe may not synthesize an incidental ordinary dough.");
                Assert.That(result.GetTotalPrototypeQuantity("Flour"),Is.EqualTo(FixedPoint2.New(15)));
                Assert.That(result.GetTotalPrototypeQuantity("Water"),Is.EqualTo(FixedPoint2.New(10)));
            });
        });
    }

    [Test]
    public async Task OrdinaryBowlCanStillMakeDoughFromPaidFlourAndWater()
    {
        var bowl = await SpawnTarget("FoodBowlBig");
        var water = await FilledBeaker("Water",10);
        await Aim(bowl);
        for (var i = 0; i < 2; i++) await Click();
        await Server.WaitAssertion(() => Assert.That(Amount(bowl,"Water"), Is.EqualTo(FixedPoint2.New(10))));
        await Drop();
        await PourFlour(bowl);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Amount(bowl,"Flour"),Is.EqualTo(FixedPoint2.Zero));
            Assert.That(Amount(bowl,"Water"),Is.EqualTo(FixedPoint2.Zero));
            Assert.That(SEntMan.EntityQuery<MetaDataComponent>().Count(m=> m.EntityPrototype?.ID == "FoodDough"), Is.EqualTo(1));
        });
    }
}
