using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Content.Tests.Server;

public sealed partial class ExchangeBankTests
{
    [Test]
    public async Task OutpostPurchasesPersistOnceWithAnAuditAndNeverWithdrawPlayerSavings()
    {
        var epoch = Guid.NewGuid(); long paid = 0;
        for (var minute = 0; minute <= 30; minute++)
        {
            await using var db = new SqliteServerDbContext(_options);
            paid += (await ExchangeOperations.SampleOutposts(db, epoch, minute * 60000L, 50, 2000, 221)).Sum(p => p.Cost);
        }
        Assert.That(paid, Is.GreaterThan(0).And.LessThanOrEqualTo(50000));
        await using var check = new SqliteServerDbContext(_options);
        Assert.That(await ExchangeOperations.SampleOutposts(check, epoch, 1800000, 50, 2000, 221), Is.Empty);
        var notices = await check.BankFinancialOperations.Where(p => p.Kind == "crypto_outpost_purchase").ToArrayAsync();
        Assert.That(notices.Sum(p => p.Amount), Is.EqualTo(paid));
        foreach (var notice in notices)
            Assert.That(await check.LagoonEconomyRecords.AnyAsync(r => r.Id == ExchangeOperations.AuditPrefix + notice.TransactionId.ToString("N")), Is.True);
        var player = await ExchangeOperations.Read(check, _user, 0, 1800000);
        Assert.That(player.Bank, Is.EqualTo(800000));
        Assert.That(player.Wallet, Is.Empty);
        Assert.That(player.Market.Pools.Values.Sum(p => p.Cash + p.FeesBurned), Is.EqualTo(paid));
        Assert.That((await check.Preference.SingleAsync()).LagoonCoins, Is.EqualTo(100));
    }
}
