using System.Threading.Tasks;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Spawners;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class FtlRetirementTests : InteractionTest
{
    [Test]
    public async Task TimedDespawnBeforeTransferLeavesFtlStateSerializable()
    {
        EntityUid ship = default, marker = default;
        await Server.WaitAssertion(() =>
        {
            // No ShuttleComponent here. Hold the transfer while the timer runs.
            ship = SEntMan.SpawnAttachedTo(null, MapData.GridCoords);
            var ftl = SEntMan.AddComponent<FTLComponent>(ship);
            ftl.TargetCoordinates = MapData.GridCoords;
            marker = SEntMan.SpawnEntity("FtlVisualizerEntity", MapData.GridCoords);
            SEntMan.GetComponent<FtlVisualizerComponent>(marker).Grid = ship;
            SEntMan.GetComponent<TimedDespawnComponent>(marker).Lifetime = 0.01f;
            ftl.VisualizerEntity = marker;
            Assert.That(SEntMan.GetComponentState(SEntMan.EventBus, ftl, ServerSession, GameTick.Zero), Is.Not.Null);
        });

        await Server.WaitRunTicks(5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(marker), Is.False);
            var ftl = SEntMan.GetComponent<FTLComponent>(ship);
            Assert.That(ftl.VisualizerEntity, Is.Null);
            Assert.That(SEntMan.GetComponentState(SEntMan.EventBus, ftl, ServerSession, GameTick.Zero), Is.Not.Null);
            SEntMan.DeleteEntity(ship);
        });
    }

    [Test]
    public async Task ExpiringArrivalMarkerOnlyClearsItsOwnNetworkReference()
    {
        await Server.WaitAssertion(() =>
        {
            var ship = MapData.Grid.Owner;
            var ftl = SEntMan.AddComponent<FTLComponent>(ship);
            ftl.TargetCoordinates = MapData.GridCoords;
            var previous = SEntMan.SpawnEntity("FtlVisualizerEntity", MapData.GridCoords);
            var current = SEntMan.SpawnEntity("FtlVisualizerEntity", MapData.GridCoords);
            SEntMan.GetComponent<FtlVisualizerComponent>(previous).Grid = ship;
            SEntMan.GetComponent<FtlVisualizerComponent>(current).Grid = ship;
            ftl.VisualizerEntity = current;

            SEntMan.DeleteEntity(previous);
            Assert.That(ftl.VisualizerEntity, Is.EqualTo(current));

            // TimedDespawn can win the race with a deferred transfer in a busy tick.
            SEntMan.DeleteEntity(current);
            Assert.That(ftl.VisualizerEntity, Is.Null);
            Assert.That(ftl.TargetCoordinates, Is.EqualTo(MapData.GridCoords));
            SEntMan.RemoveComponent<FTLComponent>(ship);
        });
    }
}
