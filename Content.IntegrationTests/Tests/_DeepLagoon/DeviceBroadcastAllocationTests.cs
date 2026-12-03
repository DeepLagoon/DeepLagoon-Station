using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.DeviceNetwork.Events;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class DeviceBroadcastAllocationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task BroadcastFilteringKeepsRecipientsAndBoundsSmallAllowList(bool allow)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var sender = entities.SpawnEntity(null, world.GridCoords);
            var list = entities.AddComponent<DeviceListComponent>(sender);
#pragma warning disable RA0002
            list.IsAllowList = allow;
            var recipients = new HashSet<DeviceNetworkComponent>();
            for (var i = 0; i < 1024; i++)
            {
                var uid = entities.SpawnEntity(null, world.GridCoords);
                recipients.Add(entities.AddComponent<DeviceNetworkComponent>(uid));
                if (i < 2) list.Devices.Add(uid);
            }
            var selected = recipients.Where(r => list.Devices.Contains(r.Owner) == allow).ToHashSet();
#pragma warning restore RA0002
            var ev = new BeforeBroadcastAttemptEvent(recipients);
            entities.EventBus.RaiseLocalEvent(sender, ev);
            Assert.That(ev.Cancelled, Is.False);
            Assert.That(ev.ModifiedRecipients, Is.EquivalentTo(selected));
            Assert.That(recipients, Has.Count.EqualTo(1024), "Filtering must not mutate the source network's recipient set.");
            if (allow)
                Assert.That(ev.ModifiedRecipients!.EnsureCapacity(0), Is.LessThan(32),
                    "A two-device allow list must not allocate a network-sized buffer.");
        });
        await pair.CleanReturnAsync();
    }
}
