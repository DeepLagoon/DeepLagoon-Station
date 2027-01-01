using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Lathe.Components;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Systems;
using Content.Shared._DV.Construction;
using Content.Shared.Atmos;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Research.Components;
using Content.Shared.Wires;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

/// <summary>
/// Real console and techfab protocol, materials, seed result, the existing
/// retrofit kit, and ordinary beaker transfer. The prior harvest tests prove
/// the source of the gel; here a botanist's delivered beaker and the kit are
/// fixtures, not a free grant during gameplay.
/// </summary>
[TestFixture]
public sealed class BotanyThermogelPlayerTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";
    private const string Seed = "DLThermoaloeSeeds";
    private const string Species = "DLThermoaloePlants";
    private const string Gel = "DLBotanicalThermogel";
    private const string Recipe = "DLThermoaloeStarterCultureRecipe";

    // A research server dedicated to the two disciplines involved in this
    // playthrough keeps unrelated catalogue previews out of this fixture.
    // The real server, console, prerequisite checks and native BUI still run.
    [TestPrototypes]
    private const string LabPrototype = @"
- type: entity
  id: DLThermogelPlayerLabServer
  parent: ResearchAndDevelopmentServer
  components:
  - type: TechnologyDatabase
    supportedDisciplines:
    - Experimental
    - CivilianServices
";

    [Test]
    public async Task GelContainingPoursAreRejectedWithoutLossUntilARealHyperUpgrade()
    {
        NetEntity ordinary = default, cryo = default, hyper = default;
        await Server.WaitPost(() =>
        {
            for (var x = 0; x < 4; x++)
            for (var y = 0; y < 4; y++)
                MapMan.SetTile(MapData.Grid, new Vector2i(x, y), new Tile(TileMan[Plating].TileId));
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            Transform.SetCoordinates(SPlayer, At(0.5f, 0.5f));
            ordinary = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ServiceTechFab", At(1.5f, 1.5f)));
            cryo = SEntMan.GetNetEntity(SEntMan.SpawnEntity("Protolathe", At(1.5f, 0.5f)));
            hyper = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ProtolatheHyperConvection", At(0.5f, 1.5f)));
            // Exactly the component registry installed by the real cryo kit.
            var kit = SEntMan.SpawnEntity("LatheUpgradeKitCryo", At(2.5f, 2.5f));
            SEntMan.AddComponents(ToServer(cryo), SEntMan.GetComponent<UpgradeKitComponent>(kit).Components);
            SEntMan.DeleteEntity(kit);
            foreach (var device in new[] { ordinary, cryo, hyper })
                SEntMan.System<PowerReceiverSystem>().SetNeedsPower(ToServer(device), false);
        });
        await RunSeconds(1);
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();

        async Task<NetEntity> FilledBeaker(params (string Id, int Amount)[] contents)
        {
            var item = await PlaceInHands("Beaker");
            await Server.WaitPost(() =>
            {
                Assert.That(solutions.TryGetDrainableSolution(ToServer(item), out var sol, out _), Is.True);
                foreach (var (id, amount) in contents)
                    Assert.That(solutions.TryAddReagent(sol!.Value, id, amount), Is.True);
            });
            await RunTicks(5);
            return item;
        }

        FixedPoint2 InBeaker(NetEntity item, string id)
        {
            Assert.That(solutions.TryGetDrainableSolution(ToServer(item), out _, out var solution), Is.True);
            return solution!.GetTotalPrototypeQuantity(id);
        }

        FixedPoint2 InLathe(NetEntity machine, string id)
        {
            Assert.That(solutions.TryGetSolution(ToServer(machine), "lube", out _, out var solution), Is.True);
            return solution!.GetTotalPrototypeQuantity(id);
        }

        var mixture = await FilledBeaker((Gel, 10), ("Water", 10));
        foreach (var device in new[] { ordinary, cryo })
        {
            await SetDevice(device);
            await Click();
            await Server.WaitAssertion(() =>
            {
                Assert.That(InBeaker(mixture, Gel), Is.EqualTo(FixedPoint2.New(10)));
                Assert.That(InBeaker(mixture, "Water"), Is.EqualTo(FixedPoint2.New(10)));
                Assert.That(InLathe(device, Gel), Is.EqualTo(FixedPoint2.Zero));
                Assert.That(InLathe(device, "Water"), Is.EqualTo(FixedPoint2.Zero));
            });
        }
        await SetDevice(hyper);
        await Click();
        await Server.WaitAssertion(() =>
        {
            Assert.That(InLathe(hyper, Gel), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(InLathe(hyper, "Water"), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(InBeaker(mixture, Gel) + InLathe(hyper, Gel), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(InBeaker(mixture, "Water") + InLathe(hyper, "Water"), Is.EqualTo(FixedPoint2.New(10)));
        });

        await SetDevice(ordinary);
        var lube = await FilledBeaker(("SpaceLube", 10));
        await Click();
        await Server.WaitAssertion(() =>
        {
            Assert.That(InLathe(ordinary, "SpaceLube"), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(InBeaker(lube, "SpaceLube") + InLathe(ordinary, "SpaceLube"), Is.EqualTo(FixedPoint2.New(10)));
        });

        // Actual screwdriver/kit interactions: the same ordinary machine must now accept gel.
        await PlaceInHands("Screwdriver");
        await Click();
        await AwaitDoAfters();
        await PlaceInHands("LatheUpgradeKitHyper");
        await Click();
        await AwaitDoAfters();
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<LatheHeatProducingComponent>(ToServer(ordinary)), Is.True));
        await PlaceInHands("Screwdriver");
        await Click();
        await AwaitDoAfters();
        var gel = await FilledBeaker((Gel, 10));
        await Click();
        await Server.WaitAssertion(() =>
        {
            Assert.That(InLathe(ordinary, Gel), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(InBeaker(gel, Gel) + InLathe(ordinary, Gel), Is.EqualTo(FixedPoint2.New(10)));
        });
    }

    [Test]
    public async Task PaidResearchAndServiceTechfabPrintThenConsumeDeliveredThermogel()
    {
        NetEntity server = default, console = default, fab = default;
        await Server.WaitPost(() =>
        {
            for (var x = 0; x < 4; x++)
            for (var y = 0; y < 4; y++)
                MapMan.SetTile(MapData.Grid, new Vector2i(x, y), new Tile(TileMan[Plating].TileId));
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            Transform.SetCoordinates(SPlayer, At(0.5f, 0.5f));
            server = SEntMan.GetNetEntity(SEntMan.SpawnEntity("DLThermogelPlayerLabServer", At(0.5f, 1.5f)));
            console = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ComputerResearchAndDevelopment", At(1.5f, 0.5f)));
            fab = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ServiceTechFab", At(1.5f, 1.5f)));
            // Surrounding safe air is immutable. The fab needs an actual mutable gas
            // target to exercise heat reduction while the player uses the real print BUI.
            var fabAir = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            fabAir.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
            fabAir.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            var atmosphere = SEntMan.System<AtmosphereSystem>();
            var fabTile = SEntMan.System<SharedTransformSystem>().GetGridTilePositionOrDefault(ToServer(fab));
            atmosphere.SetInitialTileAtmosphere(MapData.Grid.Owner, [fabTile], fabAir);
            Assert.That(atmosphere.GetTileMixture(ToServer(fab))!.Immutable, Is.False);
            foreach (var device in new[] { server, console, fab })
            {
                var uid = ToServer(device);
                SEntMan.System<PowerReceiverSystem>().SetNeedsPower(uid, false);
                SEntMan.System<PowerReceiverSystem>().SetPowerDisabled(uid, false);
            }
            var research = SEntMan.System<ResearchSystem>();
            var database = SEntMan.GetComponent<TechnologyDatabaseComponent>(ToServer(server));
            Assert.That(research.GetDisciplineTiers(database).Keys,
                Is.EquivalentTo(new[] { "Experimental", "CivilianServices" }));
            research.RegisterClient(ToServer(console), ToServer(server));
            research.RegisterClient(ToServer(fab), ToServer(server));
            research.ModifyServerPoints(ToServer(server), 25500);
        });
        await RunSeconds(1);
        await Server.WaitAssertion(() =>
        {
            foreach (var device in new[] { server, console, fab })
                Assert.That(SEntMan.GetComponent<ApcPowerReceiverComponent>(ToServer(device)).Powered, Is.True);
        });

        await SetDevice(console);
        await Click();
        await RunTicks(10);
        // Normal R&D console network purchase. Its existing server-side rules
        // must deduct the exact price and enforce prerequisite order.
        await SendBui(ResearchConsoleUiKey.Key, new ConsoleUnlockTechnologyMessage("DLBioThermalCultivation"));
        await AssertResearch(server, "DLBioThermalCultivation", 25500, false);
        await BuyTechnology(server, "BasicParts", 17000);
        await BuyTechnology(server, "Hydroponics", 8500);
        await BuyTechnology(server, "DLBioThermalCultivation", 0);
        await CloseBui(ResearchConsoleUiKey.Key);

        await SetDevice(fab);
        foreach (var (item, count) in new[] { ("SheetGlass", 6), ("SheetPlastic", 6), ("IngotGold", 2), ("SheetSteel", 2) })
        {
            await PlaceInHands(item, count);
            await Click();
            await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.Null));
        }
        await AssertMaterials(fab, 600, 600, 200, 200);
        await OpenFabAndQueue();
        await RunSeconds(12);
        await AssertSeedCount(1);
        await AssertMaterials(fab, 350, 350, 100, 100);
        await CloseBui(LatheUiKey.Key);

        // There is no separate researched hyper-convection protolathe board
        // on this build. Players actually install the industrial upgrade kit.
        await PlaceInHands("Screwdriver");
        await Click();
        await AwaitDoAfters();
        await Server.WaitAssertion(() => Assert.That(SEntMan.System<SharedWiresSystem>().IsPanelOpen(ToServer(fab)), Is.True));
        await PlaceInHands("LatheUpgradeKitHyper");
        await Click();
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Hands.ActiveHandEntity, Is.Null);
            Assert.That(SEntMan.HasComponent<LatheHeatProducingComponent>(ToServer(fab)), Is.True);
        });
        await PlaceInHands("Screwdriver");
        await Click();
        await AwaitDoAfters();
        await Server.WaitAssertion(() => Assert.That(SEntMan.System<SharedWiresSystem>().IsPanelOpen(ToServer(fab)), Is.False));

        // Simulate delivery of the gel already extracted by our botanist.
        // Refill through the usual held-beaker click, not a direct reservoir insert.
        var beaker = await PlaceInHands("Beaker");
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        await Server.WaitPost(() =>
        {
            Assert.That(solutions.TryGetDrainableSolution(ToServer(beaker), out var sol, out _), Is.True);
            Assert.That(solutions.TryAddReagent(sol!.Value, Gel, 20), Is.True);
        });
        await RunTicks(5);
        await Click();
        FixedPoint2 loaded = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetDrainableSolution(ToServer(beaker), out _, out var b), Is.True);
            loaded = GelAmount(fab);
            Assert.That(loaded, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(b!.GetTotalPrototypeQuantity(Gel) + loaded, Is.EqualTo(FixedPoint2.New(20)));
        });
        await Drop();
        await RunSeconds(2);
        await Server.WaitAssertion(() => Assert.That(GelAmount(fab), Is.EqualTo(loaded), "Idle lathes consume no coolant."));

        await OpenFabAndQueue();
        await RunSeconds(18);
        await AssertSeedCount(2);
        // Existing hyper-convection kit saves 20% of materials. Gel is a
        // separate consumable; it must not further discount the recipe.
        await AssertMaterials(fab, 150, 150, 20, 20);
        FixedPoint2 remaining = default;
        await Server.WaitAssertion(() =>
        {
            remaining = GelAmount(fab);
            Assert.That(remaining, Is.GreaterThanOrEqualTo(FixedPoint2.Zero));
            Assert.That(remaining, Is.LessThan(loaded));
        });
        await RunSeconds(2);
        await Server.WaitAssertion(() => Assert.That(GelAmount(fab), Is.EqualTo(remaining)));
    }

    private EntityCoordinates At(float x, float y) => new(MapData.Grid.Owner, new Vector2(x, y));

    private async Task SetDevice(NetEntity device)
    {
        Target = device;
        await Server.WaitAssertion(() => TargetCoords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(ToServer(device)).Coordinates));
        await RunTicks(5);
    }

    private async Task Click()
    {
        await PressKey(EngineKeyFunctions.Use, coordinates: TargetCoords, cursorEntity: Target);
        await RunTicks(5);
    }

    private async Task BuyTechnology(NetEntity server, string technology, int remaining)
    {
        await SendBui(ResearchConsoleUiKey.Key, new ConsoleUnlockTechnologyMessage(technology));
        await AssertResearch(server, technology, remaining, true);
    }

    private async Task AssertResearch(NetEntity server, string technology, int points, bool unlocked)
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(ToServer(server)).Points, Is.EqualTo(points));
            Assert.That(SEntMan.System<ResearchSystem>().IsTechnologyUnlocked(ToServer(server), technology), Is.EqualTo(unlocked));
        });
    }

    private async Task AssertMaterials(NetEntity fab, int glass, int plastic, int gold, int steel)
    {
        await Server.WaitAssertion(() =>
        {
            var storage = SEntMan.System<SharedMaterialStorageSystem>();
            Assert.That(storage.GetMaterialAmount(ToServer(fab), "Glass"), Is.EqualTo(glass));
            Assert.That(storage.GetMaterialAmount(ToServer(fab), "Plastic"), Is.EqualTo(plastic));
            Assert.That(storage.GetMaterialAmount(ToServer(fab), "Gold"), Is.EqualTo(gold));
            Assert.That(storage.GetMaterialAmount(ToServer(fab), "Steel"), Is.EqualTo(steel));
        });
    }

    private async Task OpenFabAndQueue()
    {
        await Click();
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<LatheUpdateState>(CTarget!.Value, LatheUiKey.Key, out var state), Is.True);
            Assert.That(state!.Recipes.Any(recipe => recipe.Id == Recipe), Is.True);
        });
        await SendBui(LatheUiKey.Key, new LatheQueueRecipeMessage(Recipe, 1));
    }

    private async Task AssertSeedCount(int count)
    {
        await Server.WaitAssertion(() =>
        {
            var seeds = SEntMan.EntityQuery<SeedComponent>().Where(seed => seed.PlantProtoId.Id == Species).ToArray();
            Assert.That(seeds, Has.Length.EqualTo(count));
            Assert.That(seeds.All(seed => SEntMan.GetComponent<MetaDataComponent>(seed.Owner).EntityPrototype?.ID == Seed), Is.True);
        });
    }

    private FixedPoint2 GelAmount(NetEntity machine)
    {
        Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(ToServer(machine), "lube", out _, out var solution), Is.True);
        return solution!.GetTotalPrototypeQuantity(Gel);
    }
}
