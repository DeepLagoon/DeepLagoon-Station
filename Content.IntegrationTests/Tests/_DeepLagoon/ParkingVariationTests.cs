using System;
using System.Collections.Generic;
using System.Linq;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.Station.Components;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.Maps;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingVariationTests
{
    private const string Vessel = "Keelback";
    private const string Trash = "BasicTrashVariationPass";
    private const string Puddles = "BasicPuddleMessVariationPass";
    private const string Control = "BasicDecalDirtVariationPass";

    // Observe the dispatch itself. Both messes can randomly produce nothing on a small grid.
    private sealed class VariationProbe : EntitySystem
    {
        public EntityUid Grid;
        public readonly List<string> Passes = new();

        public override void Initialize() => SubscribeLocalEvent<MetaDataComponent, StationVariationPassEvent>(OnPass);

        private void OnPass(EntityUid uid, MetaDataComponent meta, ref StationVariationPassEvent ev)
        {
            if (Exists(Grid) && EntityManager.System<StationSystem>().GetOwningStation(Grid) == ev.Station.Owner)
                Passes.Add(meta.EntityPrototype!.ID);
        }
    }

    [Test]
    public async Task RepeatedParkingRestoresSkipOnlyFreshMessesAndKeepExistingItems()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var parking = entities.System<ParkingSystem>();
            var stations = entities.System<StationSystem>();
            var ticker = entities.System<GameTicker>();
            var probe = entities.System<VariationProbe>();
            ticker.AddGameRule("FrontierRoundstartVariation");
            ticker.AddGameRule(Control);
            entities.RunMapInit(map.Grid, entities.GetComponent<MetaDataComponent>(map.Grid));
            entities.EnsureComponent<VesselComponent>(map.Grid).VesselId = Vessel;
            entities.SpawnAttachedTo("FoodPacketChipsTrash", map.GridCoords);
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 100, Vessel, "Captain");
            var snapshot = parking.SerializeSnapshot(map.Grid);

            for (var cycle = 0; cycle < 2; cycle++)
            {
                var grid = parking.LoadSnapshot(snapshot);
                var ship = entities.GetComponent<ParkingShuttleComponent>(grid);
                Assert.That(ship.ReturnStation, Is.Null);
                entities.System<SharedTransformSystem>().SetCoordinates(grid, new EntityCoordinates(map.MapUid, 20, 20));
                entities.RemoveComponent<ParkingStagingSnapshotComponent>(grid);
                var wrapper = entities.AllEntities<TransformComponent>().Single(x => x.Comp.GridUid == grid &&
                    entities.GetComponent<MetaDataComponent>(x.Owner).EntityPrototype?.ID == "FoodPacketChipsTrash").Owner;
                probe.Grid = grid;
                probe.Passes.Clear();
                parking.RestoreStationMembership((grid, ship), null);
                var station = stations.GetOwningStation(grid)!.Value;
                Assert.That(entities.HasComponent<StationVariationHasRunComponent>(station), Is.True);
                Assert.That(probe.Passes, Does.Contain(Control));
                Assert.That(probe.Passes, Does.Not.Contain(Trash));
                Assert.That(probe.Passes, Does.Not.Contain(Puddles));
                Assert.That(entities.GetComponent<TransformComponent>(wrapper).GridUid, Is.EqualTo(grid));

                stations.RemoveGridFromStation(station, grid);
                ship.ReturnStation = station;
                probe.Passes.Clear();
                parking.RestoreStationMembership((grid, ship), null);
                Assert.That(stations.GetOwningStation(grid), Is.EqualTo(station));
                Assert.That(probe.Passes, Is.Empty);
                snapshot = parking.SerializeSnapshot(grid);
                stations.RemoveGridFromStation(station, grid);
                stations.DeleteStation(station);
                entities.DeleteEntity(grid);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NewStationsAndCompensationShipsStillRunBothPasses()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var stations = entities.System<StationSystem>();
            var probe = entities.System<VariationProbe>();
            entities.System<GameTicker>().AddGameRule("FrontierRoundstartVariation");
            var config = pair.Server.ResolveDependency<IPrototypeManager>().Index<GameMapPrototype>(Vessel).Stations[Vessel];
            var grid = map.Grid.Owner;
            entities.EnsureComponent<VesselComponent>(grid).VesselId = Vessel;
            probe.Grid = grid;

            void CheckNewStation()
            {
                Assert.That(probe.Passes, Does.Contain(Trash));
                Assert.That(probe.Passes, Does.Contain(Puddles));
                var station = stations.GetOwningStation(grid)!.Value;
                stations.RemoveGridFromStation(station, grid);
                stations.DeleteStation(station);
                probe.Passes.Clear();
            }

            stations.InitializeNewStation(config, [grid]);
            CheckNewStation();
            var ship = entities.EnsureComponent<ParkingShuttleComponent>(grid);
            var slot = new ShuttleCompensationSlot(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "backup", false);
            entities.System<ParkingSystem>().RestoreStationMembership((grid, ship), slot);
            CheckNewStation();
            entities.System<ShipyardSystem>().RegisterParkingStation(grid);
            CheckNewStation();
        });
        await pair.CleanReturnAsync();
    }
}
