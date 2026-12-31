using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Content.Tests.Server;

public sealed partial class SectorEconomyTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task PaidDeliveryHandoffSurvivesRestartWithoutSecondPaymentOrIssue(bool crashed)
    {
        var profile = await ProfileId(_user);
        var cycle = await BeginCycle();
        var seller = await BasketTrader();
        var lot = await BasketLot(seller, cycle.Id, 1, 600, false);
        var run = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var now = DateTime.UtcNow;
        const string scope = "trade-handoff";
        var asset = new RecoveryAsset(Guid.NewGuid(), 1, _user, profile, 1, "Pen", RecoveryLocation.Carried, null,
            [], CrashRecoveryOperations.DefaultItemSnapshot);
        var graph = new RecoveryExternal(scope, run, [asset]);
        Guid id;
        string original;
        await using (var db = new SqliteServerDbContext(_options))
        {
            await CrashRecoveryOperations.Boot(db, scope, run, now);
            id = (await EconomyOperations.Deal(db, new(Guid.NewGuid(), _user, profile, lot, null, null), 1)).Delivery!.Value;
            original = (await EconomyOperations.ClaimDelivery(db, _user, profile, id, lease, 2)).Snapshot;
            await EconomyOperations.CompleteDelivery(db, _user, profile, id, lease, graph);
        }
        var snapshot = "economy:item:delivery-" + id.ToString("N");
        await using (var db = new SqliteServerDbContext(_options))
        {
            await EconomyOperations.CompleteDelivery(db, _user, profile, id, lease, graph);
            Assert.That((await EconomyOperations.Board(db, _user, profile)).Deliveries, Is.Empty);
            Assert.That(await db.LagoonEconomyRecords.AnyAsync(r => r.Id == snapshot), Is.True);
            Assert.ThrowsAsync<InvalidOperationException>(() =>
                EconomyOperations.ClaimDelivery(db, _user, profile, id, Guid.NewGuid(), 999999));
            Assert.ThrowsAsync<InvalidOperationException>(() =>
                EconomyOperations.ReturnUnpublishedTrade(db, _user, profile, id, Guid.NewGuid(), graph));
            Assert.ThrowsAsync<InvalidOperationException>(() =>
                EconomyOperations.ReturnUnpublishedTrade(db, _user, profile, id, lease,
                    graph with { Assets = [asset with { Revision = 2 }] }));
        }
        await using (var db = new SqliteServerDbContext(_options))
        {
            if (crashed)
            {
                var reboot = await CrashRecoveryOperations.Boot(db, scope, Guid.NewGuid(), now.AddMinutes(2));
                Assert.That(reboot.Incidents.SelectMany(i => i.Assets)
                    .Any(a => a.Identity == asset.Identity && a.Location == RecoveryLocation.Carried), Is.False);
                Assert.That(reboot.Incidents.SelectMany(i => i.ExternalAssets ?? []), Does.Not.Contain(asset.Identity));
            }
            else
                await EconomyOperations.ReturnUnpublishedTrade(db, _user, profile, id, lease, graph);
        }

        await CloseCycle(cycle.Id);
        await ExpireCycle();
        await BeginCycle();
        await using (var db = new SqliteServerDbContext(_options))
        {
            var board = await EconomyOperations.Board(db, _user, profile);
            Assert.That(board.Bank, Is.EqualTo(799400));
            Assert.That((await EconomyOperations.Read(db, seller.User, 0)).Bank, Is.EqualTo(100600));
            Assert.That(await db.LagoonEconomyRecords.AnyAsync(r => r.Id == snapshot), Is.True);
            if (crashed)
            {
                Assert.That(board.Deliveries, Is.Empty);
                Assert.ThrowsAsync<InvalidOperationException>(() =>
                    EconomyOperations.ClaimDelivery(db, _user, profile, id, Guid.NewGuid(), 999999));
                return;
            }

            Assert.That(board.Deliveries.Single().Id, Is.EqualTo(id));
            Assert.That(board.Deliveries.Single().Lease, Is.EqualTo(Guid.Empty));
            var retry = Guid.NewGuid();
            Assert.That((await EconomyOperations.ClaimDelivery(db, _user, profile, id, retry, 3)).Snapshot, Is.EqualTo(original));
            Assert.ThrowsAsync<InvalidOperationException>(() =>
                EconomyOperations.ReturnUnpublishedTrade(db, _user, profile, id, lease, graph));
            var second = asset with { Identity = Guid.NewGuid() };
            var accepted = graph with { Assets = [second] };
            await EconomyOperations.CompleteDelivery(db, _user, profile, id, retry, accepted);
            for (var i = 0; i < 2; i++)
                await CrashRecoveryOperations.AcknowledgeDelivery(db, scope, run, second.Identity, _user, profile);
            Assert.ThrowsAsync<InvalidOperationException>(() =>
                EconomyOperations.ReturnUnpublishedTrade(db, _user, profile, id, retry, accepted));
        }
        await using (var db = new SqliteServerDbContext(_options))
        {
            var board = await EconomyOperations.Board(db, _user, profile);
            Assert.That(board.Deliveries, Is.Empty);
            Assert.That(board.Bank, Is.EqualTo(799400));
            Assert.That((await EconomyOperations.Read(db, seller.User, 0)).Bank, Is.EqualTo(100600));
            Assert.That(await db.LagoonEconomyRecords.AnyAsync(r => r.Id == snapshot), Is.False);
            Assert.That(await db.LagoonEconomyRecords.CountAsync(r => r.Id == "economy:delivered:" + id.ToString("N")), Is.EqualTo(1));
        }
    }
}
