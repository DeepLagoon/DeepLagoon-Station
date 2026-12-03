using System;
using System.Collections.Generic;
using Content.Server.Database;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ProcurementLiquidationTests
{
    private static EconomyFinance Market() => new()
    {
        Pools = new() { ["Materials"] = new() { General = 40000, Liquidation = 10000, LiquidationCapacity = 10000 } },
    };

    [Test]
    public void OneSaleIncludesFullPriceAndADiscountedTailWithoutChangingTheQuote()
    {
        var state = Market();
        var quote = state.QuoteSale(Guid.Empty, new Dictionary<string, long> { ["Materials"] = 100000 }, 100000, 1, new());
        Assert.That(quote.FullCost, Is.EqualTo(40000));
        Assert.That(quote.DiscountCost, Is.GreaterThan(0).And.LessThan(10000));
        Assert.That(state.Pools["Materials"].General, Is.EqualTo(40000));
        state.CommitSale(Guid.Empty, quote, 1);
        Assert.That(state.Pools["Materials"].General, Is.Zero);
        Assert.That(state.Spent, Is.EqualTo(quote.PaidCost));
    }

    [Test]
    public void SplittingBatchesOrUsingAnotherAccountDoesNotResetTheLiquidationCurve()
    {
        var whole = Market(); var split = Market();
        var full = whole.QuoteSale(Guid.Empty, new Dictionary<string, long> { ["Materials"] = 100000 }, 100000, 1, new());
        whole.CommitSale(Guid.Empty, full, 1);
        decimal paid = 0;
        for (var index = 0; index < 10; index++)
        {
            var part = split.QuoteSale(Guid.Empty, new Dictionary<string, long> { ["Materials"] = 10000 }, 10000, 1, new());
            split.CommitSale(Guid.Empty, part, 1); paid += part.PaidCost;
        }
        Assert.That(paid, Is.EqualTo(full.PaidCost).Within(.000001m));
        Assert.That(split.Pools["Materials"].Liquidation,
            Is.EqualTo(whole.Pools["Materials"].Liquidation).Within(.000001m));
    }

    [Test]
    public void PersonalProtectionAppliesToPartOfALargeSaleAndCannotBeReused()
    {
        var state = Market(); state.Pools["Materials"].Protected = 60000;
        var user = Guid.NewGuid();
        var quote = state.QuoteSale(user, new Dictionary<string, long> { ["Materials"] = 100000 }, 100000, 1, new());
        Assert.That(quote.FullCost, Is.EqualTo(100000));
        state.CommitSale(user, quote, 1);
        Assert.That(state.ProtectedPayments, Has.Count.EqualTo(1));
        Assert.That(state.ProtectedPayments[0].Amount, Is.EqualTo(60000));
        state.Pools["Materials"].Protected = 60000;
        Assert.That(state.QuoteSale(user, new Dictionary<string, long> { ["Materials"] = 10000 }, 10000, 2, new()).FullCost, Is.Zero);
        Assert.That(state.QuoteSale(Guid.NewGuid(), new Dictionary<string, long> { ["Materials"] = 10000 }, 10000, 2, new()).FullCost,
            Is.EqualTo(10000), "One farmer cannot consume another account's personal protection.");
    }

    [Test]
    public void ArbitrarilyLargeProductionCannotSpendMoreThanTheLiquidationReserve()
    {
        var state = Market(); state.Pools["Materials"].General = 0;
        var quote = state.QuoteSale(Guid.Empty, new Dictionary<string, long> { ["Materials"] = long.MaxValue }, long.MaxValue, 1, new());
        Assert.That(quote.PaidCost, Is.InRange(0m, 10000m));
        state.CommitSale(Guid.Empty, quote, 1);
        Assert.That(state.Pools["Materials"].Liquidation, Is.GreaterThanOrEqualTo(0));
    }
}
