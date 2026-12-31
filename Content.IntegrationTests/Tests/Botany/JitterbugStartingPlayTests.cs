using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Storage.Components;
using Content.Shared.VendingMachines;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Botany;

/// <summary>
/// Smoke test from the public shipyard prototype and real grid, rather than a synthetic
/// tray or injected seed/reagent. InteractionTest attaches a real connected test client.
/// Position the ordinary body at adjacent work locations as fixture setup; walking,
/// purchase, door power/access and logistics remain manual playtest scenarios.
/// </summary>
public sealed class JitterbugStartingPlayTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task LoadedStarterShipSuppliesActualSeedAndMutagenToOrdinaryBotanyInteraction()
    {
        EntityUid grid = default, pot = default, packet = default, tray = default, bottle = default;
        EntityCoordinates potCoords = default, trayCoords = default, bottleCoords = default;
        FixedPoint2 originalMutagen = default;

        await Server.WaitAssertion(() =>
        {
            // Load the purchasable grid without filling, replacing or reconfiguring any
            // of its resources. Offset it away from InteractionTest's one-cell grid.
            Assert.That(ProtoMan.TryIndex<VesselPrototype>("Jitterbug", out var vessel), Is.True);
            Assert.That(vessel!.Abstract, Is.False);
            Assert.That(vessel.Group.ToString(), Is.EqualTo("Shipyard"));
            Assert.That(vessel.Classes, Does.Contain(VesselClass.Botany));
            Assert.That(vessel.Price, Is.GreaterThan(0));
            TestContext.Out.WriteLine($"Jitterbug: {vessel.Price}, map {vessel.ShuttlePath}");
            Assert.That(SEntMan.System<MapLoaderSystem>().TryLoadGrid(MapId, vessel.ShuttlePath,
                out var loaded, offset: new Vector2(100, 100)), Is.True);
            grid = loaded!.Value.Owner;

            // Inspect entities instantiated by the supported map loader, not YAML
            // string counts. Component startup also fills the real loaded inventories.
            var entities = SEntMan.EntityQuery<TransformComponent>().Where(t => t.GridUid == grid)
                .Select(t => t.Owner).ToArray();
            EntityUid[] Instances(string id) => entities.Where(uid =>
                SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == id).ToArray();
            EntityUid Single(string id) => Instances(id).Single();

            var trays = Instances("hydroponicsTray");
            Assert.That(trays, Has.Length.EqualTo(10));
            foreach (var candidate in trays)
            {
                var state = SEntMan.GetComponent<PlantTrayComponent>(candidate);
                Assert.That(state.PlantEntity, Is.Null);
                Assert.That(state.WaterLevel, Is.EqualTo(100f));
                Assert.That(state.NutritionLevel, Is.EqualTo(100f));
                Assert.That(state.ToxinLevel, Is.Zero);
            }

            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            var tank = Single("WaterTankHighCapacity");
            Assert.That(solutions.TryGetSolution(tank, "tank", out _, out var water), Is.True);
            Assert.That(water!.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(10000)));

            var bottles = Instances("UnstableMutagenChemistryBottle");
            Assert.That(bottles, Has.Length.EqualTo(4));
            foreach (var stock in bottles)
            {
                Assert.That(solutions.TryGetSolution(stock, "drink", out _, out var contents), Is.True);
                Assert.That(contents!.GetTotalPrototypeQuantity("UnstableMutagen"), Is.EqualTo(FixedPoint2.New(30)));
            }

            var nutri = SEntMan.GetComponent<VendingMachineComponent>(Single("VendingMachineNutri"));
            Assert.That(nutri.Inventory["BoxAgrichem"].Amount, Is.EqualTo(1u));
            Assert.That(nutri.Inventory["RobustHarvestChemistryBottle"].Amount, Is.EqualTo(8u));
            Assert.That(nutri.Inventory["EZNutrientChemistryBottle"].Amount, Is.EqualTo(3u));
            Assert.That(nutri.ContrabandInventory["UnstableMutagenChemistryBottle"].Amount, Is.EqualTo(1u));
            var seeds = SEntMan.GetComponent<VendingMachineComponent>(Single("VendingMachineSeeds"));
            Assert.That(seeds.Inventory["TomatoSeeds"].Amount, Is.EqualTo(5u));
            Assert.That(seeds.Inventory["BananaSeeds"].Amount, Is.EqualTo(5u));
            Assert.That(Instances("ClothingBeltPlantFilled"), Is.Not.Empty);
            Assert.That(Instances("PlantAnalyzer"), Is.Not.Empty);
            Assert.That(Instances("BoxMouthSwab"), Is.Not.Empty);
            Assert.That(Instances("Bucket"), Is.Not.Empty);
            Assert.That(Instances("LargeBeaker"), Is.Not.Empty);
            Assert.That(Instances("KitchenReagentGrinder"), Has.Length.EqualTo(1));
            Assert.That(Instances("SeedExtractor"), Has.Length.EqualTo(1));
            TestContext.Out.WriteLine($"Operational map objects: grinder={Instances("KitchenReagentGrinder").Length}, " +
                $"biogenerator={Instances("Biogenerator").Length + Instances("BiogeneratorFill").Length}, " +
                $"chemMaster={Instances("ChemMaster").Length + Instances("ChemMasterFilled").Length}, " +
                $"microwave={Instances("KitchenMicrowave").Length}");

            // The mapping contains two real starter seed packets, one in each pot.
            pot = Single("PottedPlant8");
            var stash = SEntMan.GetComponent<SecretStashComponent>(pot);
            packet = stash.ItemContainer.ContainedEntity!.Value;
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(packet).EntityPrototype!.ID, Is.EqualTo("CannabisSeeds"));
            Assert.That(Instances("CannabisSeeds"), Has.Length.EqualTo(2));

            // Pick a tray adjoining the aisle, not a synthetic target. Choose local
            // coordinates explicitly to keep the fixture independent of hatch access.
            tray = trays.Single(uid => SEntMan.GetComponent<TransformComponent>(uid).LocalPosition ==
                new Vector2(-0.5f, -0.5f));
            bottle = bottles.OrderBy(uid => SEntMan.GetComponent<TransformComponent>(uid).LocalPosition.X).First();
            potCoords = SEntMan.GetComponent<TransformComponent>(pot).Coordinates;
            trayCoords = SEntMan.GetComponent<TransformComponent>(tray).Coordinates;
            bottleCoords = SEntMan.GetComponent<TransformComponent>(bottle).Coordinates;

            Transform.SetCoordinates(SPlayer, new EntityCoordinates(grid, new Vector2(0.5f, -4.5f)));
        });
        await RunTicks(2);

        // These are normal server-side user interactions from the connected player's
        // actual body and hand. No spawning samples, forced placement, admin verbs
        // or direct mutation/planting system calls are involved.
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.InRangeUnobstructed(SPlayer, pot), Is.True);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.Null);
            InteractSys.UserInteraction(SPlayer, potCoords, pot);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(packet));
            Assert.That(SEntMan.GetComponent<SecretStashComponent>(pot).ItemContainer.ContainedEntity, Is.Null);
            // Setup the next local interaction, not a test of travel/access between rooms.
            Transform.SetCoordinates(SPlayer, new EntityCoordinates(grid, new Vector2(0.5f, -0.5f)));
        });
        await RunTicks(2);

        EntityUid plant = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.InRangeUnobstructed(SPlayer, tray), Is.True);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(packet));
            InteractSys.UserInteraction(SPlayer, trayCoords, tray);
            var state = SEntMan.GetComponent<PlantTrayComponent>(tray);
            Assert.That(state.PlantEntity, Is.Not.Null);
            plant = state.PlantEntity!.Value;
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(plant).EntityPrototype!.ID,
                Is.EqualTo("CannabisPlants"));
            Assert.That(SEntMan.IsQueuedForDeletion(packet), Is.True);
        });
        await RunTicks(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.Null);
            // The mapped bottles are loose in the owner's bridge. This fixture places
            // the actor inside the room; actual bridge authorization is NOT tested.
            Transform.SetCoordinates(SPlayer, new EntityCoordinates(grid, new Vector2(0.5f, 5.5f)));
        });
        await RunTicks(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.InRangeUnobstructed(SPlayer, bottle), Is.True);
            InteractSys.UserInteraction(SPlayer, bottleCoords, bottle);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(bottle));
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(bottle, "drink", out _, out var held), Is.True);
            originalMutagen = held!.GetTotalPrototypeQuantity("UnstableMutagen");
            Assert.That(originalMutagen, Is.EqualTo(FixedPoint2.New(30)));
            Transform.SetCoordinates(SPlayer, new EntityCoordinates(grid, new Vector2(0.5f, -0.5f)));
        });
        await RunTicks(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.InRangeUnobstructed(SPlayer, tray), Is.True);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(bottle));
            InteractSys.UserInteraction(SPlayer, trayCoords, tray);
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(bottle, "drink", out _, out var held), Is.True);
            var spent = originalMutagen - held!.GetTotalPrototypeQuantity("UnstableMutagen");
            Assert.That(spent, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(spent, Is.LessThanOrEqualTo(originalMutagen));
            var state = SEntMan.GetComponent<PlantTrayComponent>(tray);
            Assert.That(state.PlantEntity, Is.EqualTo(plant));
            Assert.That(solutions.TryGetSolution(tray, state.SoilSolutionName, out _, out var soil), Is.True);
            Assert.That(soil!.GetTotalPrototypeQuantity("UnstableMutagen"), Is.EqualTo(spent));
            TestContext.Out.WriteLine($"Actual mapped packet planted; actual mapped bottle transferred {spent} mutagen.");
        });
    }
}
