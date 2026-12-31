#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._Mono.ShipRepair;
using Content.Shared._DeepLagoon.Construction;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Charges.Components;
using Content.Shared.Charges.Systems;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Content.Shared.Stacks;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class TabletopConsolePlacementTests : InteractionTest
{
    private const string Recipe = "ConstructionComputerTabletop";
    private const string Tabletop = "ComputerTabletopCrewMonitoring";
    private const string Console = "ComputerSalvageExpedition";
    private const string Machine = "ResearchAndDevelopmentServerMerc";

    [Test]
    public async Task CompleteOnTableAndRejectOtherFramesInEitherOrder()
    {
        await SpawnTarget("TableReinforced");
        await StartConstruction(Recipe);
        await InteractUsing(Steel, 5);
        AssertPrototype("ComputerTabletopFrame");
        await InteractUsing(Wrench);
        Assert.That(SEntMan.GetComponent<TransformComponent>(STarget!.Value).Anchored, Is.True);
        await StartConstruction(Recipe, shouldSucceed: false);
        await Interact("CrewMonitoringComputerCircuitboard", Screw, (Cable, 5), (Glass, 2), Screw);
        AssertPrototype(Tabletop);
        await StartConstruction(Recipe, shouldSucceed: false);
        await StartConstruction("Computer", shouldSucceed: false);
        await StartConstruction("MachineFrame", shouldSucceed: false);
        await StartConstruction("MachineFrame2x1", shouldSucceed: false);
    }

    [Test]
    public async Task StaleGhostRejectedBeforeConsumingSteel()
    {
        await SpawnTarget(Console);
        await StartConstruction(Recipe, shouldSucceed: false);
        var steel = await PlaceInHands(Steel, 5);
        Task<bool> attempt = default!;
        await Server.WaitPost(() => attempt = SConstruction.TryStartStructureConstruction(SPlayer, Recipe,
            SEntMan.GetCoordinates(TargetCoords), Angle.Zero, senderSession: ServerSession));
        Assert.That(attempt.IsCompletedSuccessfully, Is.True);
        Assert.That(await attempt, Is.False);
        Assert.That(SEntMan.GetComponent<StackComponent>(ToServer(steel)).Count, Is.EqualTo(5));
    }

    [Test]
    public async Task OccupiedDuringConstructionReturnsMaterials()
    {
        await PlaceInHands(Steel, 5);
        Task<bool> attempt = default!;
        await Server.WaitPost(() => attempt = SConstruction.TryStartStructureConstruction(SPlayer, Recipe,
            SEntMan.GetCoordinates(TargetCoords), Angle.Zero, senderSession: ServerSession));
        Assert.That(attempt.IsCompleted, Is.False);
        await Server.WaitPost(() => SEntMan.SpawnAtPosition(Machine, SEntMan.GetCoordinates(TargetCoords)));
        await AwaitDoAfters();
        await RunTicks(5);
        Assert.That(attempt.IsCompletedSuccessfully, Is.True);
        Assert.That(await attempt, Is.False);
        await Server.WaitAssertion(() =>
        {
            var count = SEntMan.EntityQuery<StackComponent, TransformComponent>()
                .Where(e => e.Item2.MapID == MapId && e.Item1.StackTypeId == Steel)
                .Sum(e => e.Item1.Count);
            Assert.That(count, Is.EqualTo(5));
        });
    }

    [TestCase(Tabletop, "ComputerTabletopGunneryConsole")]
    [TestCase(Tabletop, Machine)]
    [TestCase("ComputerTabletopFrame", "ComputerFrame")]
    [TestCase("ComputerTabletopFrame", Tabletop)]
    [TestCase(Console, Tabletop)]
    [TestCase(Machine, Tabletop)]
    public async Task WrenchRechecksOccupancyAtCompletion(string moving, string blocker)
    {
        await SpawnTarget(moving);
        await InteractUsing(Wrench);
        var transform = SEntMan.GetComponent<TransformComponent>(STarget!.Value);
        Assert.That(transform.Anchored, Is.False);
        await Interact(awaitDoAfters: false);
        Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
        EntityUid other = default;
        await Server.WaitPost(() =>
        {
            other = SEntMan.SpawnAtPosition(blocker, transform.Coordinates);
            // A solid floor frame would push the loose frame away and cancel the tool action
            // before the occupancy check. A non-colliding anchored frame still owns its tile.
            if (blocker == "ComputerFrame")
                SEntMan.System<SharedPhysicsSystem>().SetCanCollide(other, false);
        });
        await AwaitDoAfters();
        Assert.That(transform.Anchored, Is.False);
        await Interact(awaitDoAfters: false);
        Assert.That(ActiveDoAfters.Any(), Is.False);
        Assert.That(SEntMan.EntityExists(other), Is.True);
        await Server.WaitPost(() => SEntMan.DeleteEntity(other));
        await Interact();
        Assert.That(transform.Anchored, Is.True);
    }

    [Test]
    public async Task FlatpackAndRcdLeaveTheOriginalAndResourcesIntact()
    {
        await SpawnTarget(Tabletop);
        var console = STarget!.Value;
        await SpawnTarget("CrewMonitoringComputerFlatpack");
        var pack = STarget!.Value;
        await InteractUsing("Multitool");
        Assert.That(SEntMan.EntityExists(pack), Is.True);
        Assert.That(SEntMan.EntityExists(console), Is.True);
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetComponent<TransformComponent>(console).Coordinates;
            var tool = SEntMan.SpawnAtPosition("RCD", coords);
            var rcd = SEntMan.GetComponent<RCDComponent>(tool);
            var system = SEntMan.System<RCDSystem>();
#pragma warning disable RA0002
            rcd.ProtoId = "MachineFrame";
#pragma warning restore RA0002
            Assert.That(system.TryGetMapGridData(coords, out var data), Is.True);
            bool Allowed() => system.IsRCDOperationStillValid(tool, rcd, data!.Value, null, SPlayer, false);
            Assert.That(Allowed(), Is.False);
            SEntMan.DeleteEntity(console);
            Assert.That(Allowed(), Is.True);
        });
        await Interact();
        await RunTicks(3);
        Assert.That(SEntMan.EntityExists(pack), Is.False);
    }

    [Test]
    public async Task ToolAndShipyardRecheckTheBlueprintTileBeforeRestoring()
    {
        var repairs = SEntMan.System<ShipRepairSystem>();
        var coords = new EntityCoordinates(MapData.Grid, 1.5f, .5f);
        await Server.WaitAssertion(() =>
        {
            var original = SEntMan.SpawnAtPosition(Tabletop, coords);
            repairs.GenerateRepairData(MapData.Grid);
            SEntMan.DeleteEntity(original);
        });
        var tool = ToServer(await PlaceInHands("ShipRepairDevice"));
        await Server.WaitPost(() =>
        {
            SEntMan.GetComponent<ShipRepairToolComponent>(tool).RepairTimeMultiplier = .2f;
            SEntMan.System<SharedChargesSystem>().AddCharges(tool, 300);
        });
        await RunTicks(10);
#pragma warning disable RA0002
        int Charges() => SEntMan.GetComponent<LimitedChargesComponent>(tool).Charges;
#pragma warning restore RA0002
        var before = Charges();
        await Interact((EntityUid?) null, coords, awaitDoAfters: false);
        Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
        await Server.WaitAssertion(() =>
        {
            var order = repairs.GetShipyardRepairs(MapData.Grid).Single(part => part.Prototype == Tabletop);
            SEntMan.SpawnAtPosition(Console, coords);
            Assert.That(repairs.GetShipyardRepairs(MapData.Grid).Any(part => part.Prototype == Tabletop), Is.False);
            Assert.Throws<InvalidOperationException>(() => repairs.ApplyShipyardRepair(MapData.Grid, order));
        });
        await AwaitDoAfters();
        Assert.That(Charges(), Is.EqualTo(before));
        Assert.That(MapMan.GetAnchoredEntities(MapData.Grid, coords).Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task PlacementRolesFollowPrototypeInheritance()
    {
        await Server.WaitAssertion(() =>
        {
            var placement = SEntMan.System<ConsolePlacementSystem>();
            foreach (var prototype in ProtoMan.EnumeratePrototypes<EntityPrototype>()
                         .Where(p => p.ID.StartsWith("ComputerTabletop", StringComparison.Ordinal)))
                Assert.That(placement.Kind(prototype), Is.EqualTo(ConsolePlacementKind.Tabletop), prototype.ID);
            foreach (var id in new[] { Console, Machine, "ComputerFrame", "ComputerBroken", "MachineFrame",
                         "UnfinishedMachineFrame2x1", "MachineFrameDestroyed3x3", "VendingMachineChefvend",
                         "SmartFridge", "SmartArmoryStorage", "LargeAPC", "Thruster", "Gyroscope" })
                Assert.That(placement.Kind(ProtoMan.Index<EntityPrototype>(id)), Is.EqualTo(ConsolePlacementKind.Floor), id);
            foreach (var id in new[] { "Table", "TableReinforced", "Poweredlight", "CableApcExtension",
                         "ComputerWallmountCrewMonitoring", "MachineCentrifuge" })
                Assert.That(placement.Kind(ProtoMan.Index<EntityPrototype>(id)), Is.EqualTo(ConsolePlacementKind.None), id);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task LegacyGridRemovesEveryConflictingTabletopAndItsBoard(bool parking)
    {
        var map = await Pair.CreateTestMap();
        var em = SEntMan;
        var maps = MapMan;
        var loaded = default(EntityUid);
        await Server.WaitAssertion(() =>
        {
            var plating = new Tile(TileMan[Plating].TileId);
            for (var x = 0; x < 5; x++)
                maps.SetTile(map.Grid, new Vector2i(x, 0), plating);
            EntityUid Place(int x, string id) => em.SpawnAtPosition(id, new EntityCoordinates(map.Grid, x + .5f, .5f));

            Place(0, Console);
            Place(0, Tabletop);
            Place(0, "ComputerTabletopGunneryConsole");
            Place(0, "ComputerTabletopPowerMonitoring");
            Place(0, "ComputerTabletopMassMedia");
            Place(0, "ComputerTabletopResearchAndDevelopment");
            Place(1, "ComputerTabletopShuttleAntag");
            Place(1, "ComputerTabletopIFF");
            Place(1, Machine);
            Place(2, Tabletop);
            Place(2, Tabletop);
            Place(3, "TableReinforced");
            Place(3, "CableApcExtension");
            Place(3, Tabletop);
            Place(4, Tabletop);
            em.System<SharedTransformSystem>().Unanchor(Place(4, "ComputerTabletopFrame"));

            // Save before the first tick to reproduce an old, post-MapInit grid.
            if (parking)
            {
                var store = em.System<ParkingSystem>();
                store.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
                var snapshot = store.SerializeSnapshot(map.Grid);
                em.DeleteEntity(map.Grid);
                loaded = store.LoadSnapshot(snapshot);
            }
            else
            {
                var loader = em.System<MapLoaderSystem>();
                using var writer = new StringWriter();
                Assert.That(loader.TrySaveGrid(map.Grid, writer), Is.True);
                em.DeleteEntity(map.Grid);
                using var reader = new StringReader(writer.ToString());
                Assert.That(loader.TryLoadGrid(map.MapId, reader, "console stacks", out var grid), Is.True);
                loaded = grid!.Value.Owner;
            }
        });
        await RunTicks(3);
        await Server.WaitAssertion(() =>
        {
            var grid = em.GetComponent<MapGridComponent>(loaded);
            string? Id(EntityUid uid) => em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
            string?[] At(int x) => maps.GetAnchoredEntities(loaded, grid, new Vector2i(x, 0)).Select(Id).ToArray();
            Assert.That(At(0), Is.EquivalentTo(new[] { Console }));
            Assert.That(At(1), Is.EquivalentTo(new[] { Machine }));
            Assert.That(At(2), Is.Empty);
            Assert.That(At(3), Is.EquivalentTo(new[] { "TableReinforced", "CableApcExtension", Tabletop }));
            Assert.That(At(4), Is.EquivalentTo(new[] { Tabletop }));
            var remaining = em.EntityQuery<MetaDataComponent, TransformComponent>(true)
                .Where(e => e.Item2.GridUid == loaded).Select(e => e.Item1.EntityPrototype?.ID).ToArray();
            Assert.That(remaining.Count(id => id == "ComputerTabletopFrame"), Is.EqualTo(1));
            Assert.That(remaining.Count(id => id == "CrewMonitoringComputerCircuitboard"), Is.EqualTo(2));
            Assert.That(remaining, Does.Not.Contain("GunneryControlComputerCircuitboard"));
            em.DeleteEntity(loaded);
            em.DeleteEntity(map.MapUid);
        });
    }
}
