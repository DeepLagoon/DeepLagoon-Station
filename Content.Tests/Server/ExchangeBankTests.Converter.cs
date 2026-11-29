using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Content.Tests.Server;

public sealed partial class ExchangeBankTests
{
    private async Task<(ExchangeResult State, ExchangeWalletAccess Access)> ConverterWallet(long units = 50000)
    {
        await using var db = new SqliteServerDbContext(_options);
        var state = await ExchangeOperations.Deposit(db, _user, 0, "goida", units, Guid.NewGuid(), null, 0);
        var access = await ExchangeOperations.LoginAccess(db, _user, 0, new(state.Address, "converter-password", state.ProfileId));
        return (state, access);
    }

    [Test]
    public void ConverterChanceUsesSustainedPricesAndCapsAtConfiguredMaximum()
    {
        var policy = new CryptoConversionPolicy();
        Assert.That(policy.Units, Is.EqualTo(10000));
        Assert.Throws<ArgumentException>(() => (policy with { Units = 9999 }).Validate());
        Assert.DoesNotThrow(() => policy.Validate());
        Assert.That(policy.Chance(20000), Is.EqualTo(.25));
        Assert.That(policy.Chance(40000), Is.EqualTo(.9));
        Assert.That(policy.Chance(10000), Is.EqualTo(.0625));
        var market = ExchangeMarket.Create(0);
        market.Pools["goida"].History.Clear();
        market.Pools["goida"].History.Add(new(0, 20000, 0));
        market.Pools["goida"].History.Add(new(599000, 40000, 0));
        Assert.That(CryptoConversionPolicy.Average(market, 600000, 600000), Is.EqualTo(20000m + 20000m / 600));
        Assert.That(policy.Chance(CryptoConversionPolicy.Average(market, 600000, 600000)), Is.LessThan(.251));
        Assert.That(CryptoConversionPolicy.Average(market, 1200000, 600000), Is.EqualTo(40000));
    }

    [Test]
    public async Task ConverterSuccessBurnsOnlyGoidaAndRetryCannotProduceAnotherCrystal()
    {
        var (state, access) = await ConverterWallet();
        var request = new CryptoConversionRequest(Guid.NewGuid(), 0, state.ProfileId, access.Address, access.Version, new(), 0);
        await using (var db = new SqliteServerDbContext(_options))
        {
            var result = await ExchangeOperations.ConvertGoida(db, _user, request, 600000);
            Assert.That(result.Won && result.Applied, Is.True);
            Assert.That(result.Balance, Is.EqualTo(40000));
            Assert.That(result.NextAt, Is.EqualTo(1200000));
        }
        await using (var db = new SqliteServerDbContext(_options))
        {
            var retry = await ExchangeOperations.ConvertGoida(db, _user, request, 1800000);
            Assert.That(retry.Won, Is.True);
            Assert.That(retry.Applied, Is.False);
            var current = await ExchangeOperations.Read(db, _user, 0, 1800000);
            Assert.That(current.Wallet["goida"], Is.EqualTo(40000));
            Assert.That(current.Bank, Is.EqualTo(800000));
            Assert.That(current.Market.Pools.Values.Sum(p => p.Cash), Is.Zero);
            Assert.That(await db.BankFinancialOperations.CountAsync(r => r.Kind == "crypto_convert"), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task ConverterFailedRollDoesNotSpendCoinsAndSharesCooldownAcrossMachines()
    {
        var (state, access) = await ConverterWallet();
        var request = new CryptoConversionRequest(Guid.NewGuid(), 0, state.ProfileId, access.Address, access.Version, new(), .99);
        await using (var db = new SqliteServerDbContext(_options))
        {
            var result = await ExchangeOperations.ConvertGoida(db, _user, request, 600000);
            Assert.That(result.Won, Is.False);
            Assert.That(result.Status, Is.EqualTo("failed"));
            Assert.That(result.Balance, Is.EqualTo(50000));
        }
        await using (var db = new SqliteServerDbContext(_options))
        {
            var result = await ExchangeOperations.ConvertGoida(db, _user, request with { Operation = Guid.NewGuid(), Roll = 0 }, 600001);
            Assert.That(result.Won, Is.False);
            Assert.That(result.Status, Is.EqualTo("cooldown"));
            Assert.That(result.Balance, Is.EqualTo(50000));
            Assert.That(await db.BankFinancialOperations.CountAsync(r => r.Kind == "crypto_convert"), Is.Zero);
        }
    }

    [Test]
    public async Task ConverterConcurrentMachinesCanChargeOnlyOnce()
    {
        var (state, access) = await ConverterWallet();
        async Task<CryptoConversionResult> Convert()
        {
            await using var db = new SqliteServerDbContext(_options);
            return await ExchangeOperations.ConvertGoida(db, _user,
                new(Guid.NewGuid(), 0, state.ProfileId, access.Address, access.Version, new(), 0), 600000);
        }
        var results = await Task.WhenAll(Task.Run(Convert), Task.Run(Convert));
        Assert.That(results.Count(r => r.Won), Is.EqualTo(1));
        await using var check = new SqliteServerDbContext(_options);
        Assert.That((await ExchangeOperations.Read(check, _user, 0, 600000)).Wallet["goida"], Is.EqualTo(40000));
    }

    [Test]
    public async Task ConverterPasswordChangeRevokesMachineWithoutChargingItsWallet()
    {
        var (state, access) = await ConverterWallet();
        await using (var db = new SqliteServerDbContext(_options))
            await ExchangeOperations.ChangePassword(db, _user, 0, new(access.Address, state.ProfileId, "converter-password", "new-password"));
        await using var check = new SqliteServerDbContext(_options);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await ExchangeOperations.ConvertGoida(check, _user,
            new(Guid.NewGuid(), 0, state.ProfileId, access.Address, access.Version, new(), 0), 600000));
        await using var read = new SqliteServerDbContext(_options);
        Assert.That((await ExchangeOperations.Read(read, _user, 0, 600000)).Wallet["goida"], Is.EqualTo(50000));
    }

    [Test]
    public async Task ConverterCannotChargeWalletForAnotherCharacterOrInsufficientFunds()
    {
        var (state, access) = await ConverterWallet(9999);
        await using (var db = new SqliteServerDbContext(_options))
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await ExchangeOperations.ConvertGoida(db, _user,
                new(Guid.NewGuid(), 1, state.ProfileId, access.Address, access.Version, new(), 0), 600000));
        }
        await using var check = new SqliteServerDbContext(_options);
        var result = await ExchangeOperations.ConvertGoida(check, _user,
            new(Guid.NewGuid(), 0, state.ProfileId, access.Address, access.Version, new(), 0), 600000);
        Assert.That(result.Status, Is.EqualTo("insufficient_crypto"));
        Assert.That(result.Won, Is.False);
        Assert.That(result.Balance, Is.EqualTo(9999));
    }
}
