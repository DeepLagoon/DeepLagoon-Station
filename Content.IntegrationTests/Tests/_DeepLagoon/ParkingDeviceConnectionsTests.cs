using System;
using System.Linq;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.DeviceLinking.Systems;
using Content.Server.Xenoarchaeology.Equipment.Components;
using Content.Shared.DeviceLinking;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingDeviceConnectionsTests
{
    [Test]
    public async Task ArtifactConsoleKeepsItsSelectedAnalyzerAcrossTwoParkingCycles()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            em.RunMapInit(map.Grid, em.GetComponent<MetaDataComponent>(map.Grid));
            var console = em.SpawnEntity("ComputerAnalysisConsole", map.GridCoords);
            var analyzer = em.SpawnEntity("MachineArtifactAnalyzer", map.GridCoords);
            em.SpawnEntity("MachineArtifactAnalyzer", map.GridCoords);
            em.System<DeviceLinkSystem>().LinkDefaults(null, console, analyzer);
            Assert.That(em.GetComponent<AnalysisConsoleComponent>(console).AnalyzerEntity, Is.EqualTo(analyzer));
            var parking = em.System<ParkingSystem>();
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            EntityUid grid = map.Grid;
            for (var cycle = 0; cycle < 2; cycle++)
            {
                var snapshot = parking.SerializeSnapshot(grid);
                em.DeleteEntity(grid);
                grid = parking.LoadSnapshot(snapshot);
                var restored = em.EntityQuery<AnalysisConsoleComponent, TransformComponent>(true)
                    .Single(e => e.Item2.GridUid == grid).Item1;
                var selected = em.GetComponent<DeviceLinkSourceComponent>(restored.Owner).LinkedPorts.Keys.Single();
                Assert.That(restored.AnalyzerEntity, Is.EqualTo(selected), "Recall must reconstruct the selected analyzer without MapInit.");
                Assert.That(em.GetComponent<ArtifactAnalyzerComponent>(selected).Console, Is.EqualTo(restored.Owner));
                Assert.That(em.GetComponent<ArtifactAnalyzerComponent>(selected).OriginalLoad, Is.GreaterThan(1),
                    "The analyzer must retain its normal power load for future scans.");
            }
            em.DeleteEntity(grid);
        });
        await pair.CleanReturnAsync();
    }
}
