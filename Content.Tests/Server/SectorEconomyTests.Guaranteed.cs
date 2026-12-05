using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Content.Tests.Server;

public sealed partial class SectorEconomyTests
{
    [Test]
    public async Task GuaranteedCashReceiptSurvivesRetriesWithoutSpendingAnyProcurementReserve()
    {
        var profile = await ProfileId(_user);
        var request = new EconomyProcurement(Guid.NewGuid(), _user, profile, 0, 0, new(), null, QuotaPayout: 0)
            { FlexibleSale = true, MinimumFunding = 0, GuaranteedPayout = 40000 };
        var results = await Task.WhenAll(Task.Run(() => Pay(request)), Task.Run(() => Pay(request)));
        Assert.That(results.All(result => result.Accepted), Is.True);
        Assert.That(results.Count(result => result.Applied), Is.EqualTo(1));
        await using var check = new SqliteServerDbContext(_options);
        var account = await EconomyOperations.Read(check, _user, 0);
        Assert.That(account.Bank, Is.EqualTo(800000), "The pallet issues cash; it must not also credit the bank.");
        Assert.That(account.Finance.Spent, Is.Zero);
        Assert.That(account.Finance.ProtectedPayments, Is.Empty);
        Assert.That(await check.LagoonEconomyRecords.CountAsync(row => row.Id.StartsWith("economy:npc-audit:")), Is.EqualTo(1));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await Pay(request with { GuaranteedPayout = 50000 }));
    }

    [Test]
    public async Task AGuaranteedPartDoesNotIncreaseTheBudgetDebitOfAFundedMixedSale()
    {
        await Fund();
        var profile = await ProfileId(_user);
        var request = new EconomyProcurement(Guid.NewGuid(), _user, profile, 0, 0,
            new Dictionary<string, long> { ["Industry"] = 10000 }, null, QuotaPayout: 10000)
            { FlexibleSale = true, MinimumFunding = 10000, GuaranteedPayout = 40000 };
        var result = await Pay(request);
        Assert.That(result.Accepted, Is.True);
        Assert.That(result.PaidCost, Is.EqualTo(10000));
        await using var check = new SqliteServerDbContext(_options);
        var account = await EconomyOperations.Read(check, _user, 0);
        Assert.That(account.Finance.Spent, Is.EqualTo(10000));
        Assert.That(account.Finance.ProtectedPayments.Sum(payment => payment.Amount), Is.LessThanOrEqualTo(10000));
    }
}
