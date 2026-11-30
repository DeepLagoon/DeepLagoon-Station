using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._Mono.ShipRepair;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Station.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ShipyardDirectTransferTests
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task PreparedShuttleTransfersDirectlyToDestination(bool existingShipyard, bool rejectPlacement)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        var transfers = new List<(EntityUid Grid, EntityUid Destination)>();
        EntityUid? result = null;
        EntityUid station = default;
        var completed = 0;
        var released = 0;
        var rejected = false;
        var entities = pair.Server.EntMan;
        var transforms = entities.System<SharedTransformSystem>();
        void Moved(ref MoveEvent ev)
        {
            if (ev.ParentChanged && entities.HasComponent<ShuttleComponent>(ev.Sender)
                && entities.HasComponent<MapComponent>(ev.OldPosition.EntityId)
                && entities.HasComponent<MapComponent>(ev.NewPosition.EntityId))
            {
                transfers.Add((ev.Sender, ev.NewPosition.EntityId));
                if (rejectPlacement && !rejected && ev.NewPosition.EntityId == world.MapUid)
                {
                    rejected = true;
                    transforms.SetCoordinates(ev.Sender, new EntityCoordinates(ev.OldPosition.EntityId, System.Numerics.Vector2.Zero));
                }
            }
        }
        try
        {
            await pair.Server.WaitAssertion(() => {
                var system = entities.System<ShipyardSystem>();
                if (existingShipyard) system.SetupShipyardIfNeeded();
                station = entities.SpawnEntity(null, MapCoordinates.Nullspace);
#pragma warning disable RA0002
                entities.EnsureComponent<StationDataComponent>(station).Grids.Add(world.Grid);
#pragma warning restore RA0002
                transforms.OnGlobalMoveEvent += Moved;
                Assert.That(system.TryQueuePurchaseShuttle(station,
                    new ResPath("/SharedMaps/_Mono/Shuttles/Imported/Expedition/Wyvern_mini.yml"), () => true,
                    ready => { result = ready.Grid; ready.RetainGrid = true; completed++; }, () => released++), Is.True);
            });
            var deadline = Stopwatch.StartNew();
            while (released == 0 && deadline.Elapsed < TimeSpan.FromSeconds(90)) {
                await pair.RunTicksSync(1);
                await Task.Delay(1);
            }
            await pair.Server.WaitAssertion(() => {
                if (rejectPlacement)
                {
                    Assert.That(rejected, Is.True);
                    Assert.That(released, Is.EqualTo(1));
                    Assert.That(completed, Is.Zero, "A failed placement must never reach the payment callback.");
                    Assert.That(result, Is.Null);
                    return;
                }
                Assert.That(result, Is.Not.Null);
                var grid = result!.Value;
                Assert.That(completed, Is.EqualTo(1));
                Assert.That(released, Is.EqualTo(1));
                Assert.That(entities.GetComponent<TransformComponent>(grid).MapUid, Is.EqualTo(world.MapUid));
                Assert.That(entities.GetComponent<MetaDataComponent>(grid).EntityPaused, Is.False);
                Assert.That(entities.GetComponent<ShipRepairDataComponent>(grid).Chunks, Is.Not.Empty);
                Assert.That(transfers.Where(t => t.Grid == grid).Select(t => t.Destination),
                    Is.EqualTo(new[] { world.MapUid }), "Publication must not visit an intermediate active map.");
                if (!existingShipyard)
                {
                    Assert.That(entities.System<ShipyardSystem>().ShipyardMap, Is.Null);
                    var sale = entities.System<ShipyardSystem>().TrySellShuttle(station, grid, world.Grid, out _, validateOnly: true);
                    Assert.That(sale.Error, Is.EqualTo(ShipyardSystem.ShipyardSaleError.Undocked),
                        "A directly delivered shuttle must reach docking validation without a legacy shipyard map.");
                    entities.RemoveComponent<ShuttleComponent>(world.Grid);
                    Assert.That(entities.System<ShipyardSystem>().TrySellShuttle(station, world.Grid, world.Grid, out _, validateOnly: true).Error,
                        Is.EqualTo(ShipyardSystem.ShipyardSaleError.InvalidShip), "Non-shuttle grids must remain unsellable.");
                    Assert.That(entities.System<ShipyardSystem>().ShipyardMap, Is.Null,
                        "Sale validation must not create an intermediate map.");
                }
            });
        }
        finally { await pair.Server.WaitAssertion(() => transforms.OnGlobalMoveEvent -= Moved); }
        await pair.CleanReturnAsync();
    }
}
