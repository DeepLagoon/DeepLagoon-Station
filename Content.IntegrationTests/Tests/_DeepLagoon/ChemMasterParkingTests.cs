using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ChemMasterParkingTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task LegacyBufferSurvivesStagedParkingWithoutReactingOrChangingHull(bool preserveUpgrades)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var parking = em.System<ParkingSystem>();
        EntityUid machine = default;
        IEnumerator steps = null;
        string snapshot = null;
        Dictionary<Vector2i, Tile> originalTiles = null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        await pair.Server.WaitAssertion(() =>
        {
            em.RunMapInit(map.Grid, em.GetComponent<MetaDataComponent>(map.Grid));
            var floor = map.Tile.Tile;
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), floor);
            maps.SetPaused(map.MapId, true);
            machine = em.SpawnEntity("ChemMaster", map.GridCoords);
            var solutions = em.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(machine, SharedChemMaster.BufferSolutionName, out _, out var buffer), Is.True);
            // Older live saves omitted canReact, so their buffer loads with its default true.
            // Direct reagent insertion is how ChemMaster.TransferReagents fills the buffer.
            buffer.CanReact = true;
            buffer.MaxVolume = 50;
            buffer.AddReagent("Potassium", 100);
            buffer.AddReagent("Water", 100);
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            originalTiles = maps.GetAllTiles(map.Grid, em.GetComponent<MapGridComponent>(map.Grid))
                .ToDictionary(tile => tile.GridIndices, tile => tile.Tile);
            steps = ((IEnumerable)typeof(ParkingSystem).GetMethod("FilteredSnapshotSteps", flags)!
                .Invoke(parking, new object[] { map.Grid.Owner, true, preserveUpgrades })!).GetEnumerator();
        });
        try
        {
            for (var i = 0; i < 2000 && snapshot == null; i++)
            {
                await pair.Server.WaitAssertion(() =>
                {
                    Assert.That(steps.MoveNext(), Is.True, "Preparation must yield its final snapshot.");
                    if (steps.Current is { } result)
                        snapshot = (string)result.GetType().GetProperty("Data")!.GetValue(result)!;
                });
                await pair.RunTicksSync(1);
                if (snapshot == null) await Task.Delay(1);
            }
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(snapshot, Is.Not.Null);
                var restored = parking.LoadSnapshot(snapshot);
                var restoredMachine = em.EntityQuery<MetaDataComponent, TransformComponent>(true)
                    .Single(entry => entry.Item2.GridUid == restored && entry.Item1.EntityPrototype?.ID == "ChemMaster").Item1.Owner;
                var solutions = em.System<SharedSolutionContainerSystem>();
                foreach (var owner in new[] { machine, restoredMachine })
                {
                    Assert.That(solutions.TryGetSolution(owner, SharedChemMaster.BufferSolutionName, out _, out var buffer), Is.True);
                    Assert.That(buffer.GetTotalPrototypeQuantity("Potassium").Float(), Is.EqualTo(100));
                    Assert.That(buffer.GetTotalPrototypeQuantity("Water").Float(), Is.EqualTo(100));
                    Assert.That(buffer.Volume.Float(), Is.EqualTo(200), "Legacy buffer capacity must not discard excess reagents on startup.");
                }
                foreach (var grid in new[] { map.Grid.Owner, restored })
                    Assert.That(maps.GetAllTiles(grid, em.GetComponent<MapGridComponent>(grid))
                        .ToDictionary(tile => tile.GridIndices, tile => tile.Tile), Is.EquivalentTo(originalTiles),
                        "Loading a ChemMaster buffer must not queue a blast that changes the ship between save steps.");

                // Normal chemistry outside the buffer must still react.
                var beaker = em.SpawnEntity("Beaker", map.GridCoords);
                Assert.That(solutions.TryGetSolution(beaker, "beaker", out var reagentEntity, out var mixture), Is.True);
                mixture.AddReagent("Water", 10);
                mixture.AddReagent("Potassium", 10);
                solutions.UpdateChemicals(reagentEntity.Value);
                Assert.That(mixture.GetTotalPrototypeQuantity("Potassium").Float(), Is.Zero);
                Assert.That(mixture.GetTotalPrototypeQuantity("Water").Float(), Is.Zero);
                em.DeleteEntity(restored);
                em.DeleteEntity(map.MapUid);
            });
        }
        finally { await pair.Server.WaitPost(() => (steps as IDisposable)?.Dispose()); }
        await pair.CleanReturnAsync();
    }
}
