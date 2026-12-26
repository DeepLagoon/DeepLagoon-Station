using System;
using System.IO;
using Content.Server._DeepLagoon.Economy;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class TradeMallQuotaTests
{
    [Test]
    public void ClockRollbackKeepsTheLatestDayForBothLimitsAndRefunds()
    {
        var player = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 26).DayNumber;
        using var store = new TradeMallQuotaStore(":memory:");
        Assert.That(store.ReservePurchase(player, day), Is.EqualTo(day));
        Assert.That(store.RecordSale(player, day, false), Is.EqualTo(1));
        Assert.That(store.GetRemaining(player, day - 1), Is.EqualTo((49, 49, day)));

        var reservation = store.ReservePurchase(player, day - 1);
        Assert.That(reservation, Is.EqualTo(day));
        Assert.That(store.GetRemaining(player, day - 1), Is.EqualTo((48, 49, day)));
        store.CancelPurchase(player, reservation.Value);
        Assert.That(store.GetRemaining(player, day), Is.EqualTo((49, 49, day)));

        for (var i = 2; i <= 50; i++)
        {
            Assert.That(store.RecordSale(player, day - 1, false), Is.EqualTo(i));
            Assert.That(store.ReservePurchase(player, day - 1), Is.EqualTo(day));
        }
        Assert.That(store.ReservePurchase(player, day - 1), Is.Null);
        Assert.That(store.RecordSale(player, day - 1, false), Is.Null);
        Assert.That(store.RecordSale(player, day - 1, true), Is.EqualTo(51));
        Assert.That(store.RecordSale(player, day, true), Is.EqualTo(52));
        Assert.That(store.GetRemaining(player, day - 1), Is.EqualTo((0, 0, day)));
        Assert.That(store.GetRemaining(player, day), Is.EqualTo((0, 0, day)));
        Assert.That(store.GetRemaining(player, day + 1), Is.EqualTo((50, 50, day + 1)));
        Assert.That(store.RecordSale(player, day + 1, false), Is.EqualTo(1));
        Assert.That(store.ReservePurchase(player, day + 1), Is.EqualTo(day + 1));
        store.CancelPurchase(player, day);
        Assert.That(store.GetRemaining(player, day + 1), Is.EqualTo((49, 49, day + 1)));
    }

    [Test]
    public void IndependentAccountQuotasSurviveReopeningAndResetAtMoscowMidnight()
    {
        var path = Path.Combine(Path.GetTempPath(), $"trade-mall-{Guid.NewGuid():N}.sqlite3");
        var player = Guid.NewGuid();
        var other = Guid.NewGuid();
        var beforeMidnight = new DateTimeOffset(2026, 12, 17, 20, 59, 59, TimeSpan.Zero);
        var day = TradeMallQuotaStore.MoscowDay(beforeMidnight);
        var nextDay = TradeMallQuotaStore.MoscowDay(beforeMidnight.AddSeconds(1));

        try
        {
            Assert.That(nextDay, Is.EqualTo(day + 1));
            using (var store = new TradeMallQuotaStore(path))
            {
                Assert.That(store.GetRemaining(player, day), Is.EqualTo((50, 50, day)));
                for (var i = 1; i <= 50; i++)
                {
                    Assert.That(store.ReservePurchase(player, day), Is.EqualTo(day));
                    Assert.That(store.GetRemaining(player, day), Is.EqualTo((50 - i, 51 - i, day)));
                    Assert.That(store.RecordSale(player, day, crafted: false), Is.EqualTo(i));
                }
            }

            using (var store = new TradeMallQuotaStore(path))
            {
                Assert.That(store.GetRemaining(player, day), Is.EqualTo((0, 0, day)));
                Assert.That(store.ReservePurchase(player, day), Is.Null);
                Assert.That(store.RecordSale(player, day, crafted: false), Is.Null);
                Assert.That(store.RecordSale(player, day, crafted: true), Is.EqualTo(51));
                Assert.That(store.RecordSale(player, day, crafted: true), Is.EqualTo(52));
                Assert.That(store.GetRemaining(player, day), Is.EqualTo((0, 0, day)));
                Assert.That(store.GetRemaining(player, nextDay), Is.EqualTo((50, 50, nextDay)));
                Assert.That(store.GetRemaining(player, day), Is.EqualTo((0, 0, day)));

                Assert.That(store.GetRemaining(other, day), Is.EqualTo((50, 50, day)));
                Assert.That(store.ReservePurchase(other, day), Is.EqualTo(day));
                Assert.That(store.RecordSale(other, day, crafted: false), Is.EqualTo(1));

                for (var i = 1; i <= 50; i++)
                {
                    Assert.That(store.RecordSale(player, nextDay, crafted: false), Is.EqualTo(i));
                    Assert.That(store.ReservePurchase(player, nextDay), Is.EqualTo(nextDay));
                }

                store.CancelPurchase(player, day);
                Assert.That(store.ReservePurchase(player, nextDay), Is.Null);
                store.CancelPurchase(player, nextDay);
                Assert.That(store.GetRemaining(player, nextDay), Is.EqualTo((1, 0, nextDay)));
                Assert.That(store.ReservePurchase(player, nextDay), Is.EqualTo(nextDay));
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }
    }
}
