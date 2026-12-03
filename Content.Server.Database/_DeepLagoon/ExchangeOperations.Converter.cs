using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Content.Server.Database;

public sealed record CryptoConversionPolicy(long IntervalMs = 600000, long WindowMs = 600000,
    double BaseChance = .25, double MaximumChance = .9, long Units = 10 * ExchangeMarket.UnitsPerCoin)
{
    public void Validate()
    {
        if (IntervalMs is < 1000 or > 86400000 || WindowMs is < 1000 or > 86400000 ||
            !double.IsFinite(BaseChance) || !double.IsFinite(MaximumChance) ||
            BaseChance is < 0 or > 1 || MaximumChance is < 0 or > 1 || BaseChance > MaximumChance ||
            Units is < 10 * ExchangeMarket.UnitsPerCoin or > ExchangeMarket.MaxOrderUnits) throw new ArgumentException("invalid_conversion");
    }

    public double Chance(decimal average)
    {
        var ratio = Math.Clamp(average / 20000m, 0, 1000);
        return Math.Min(MaximumChance, BaseChance * (double)(ratio * ratio));
    }

    /// <summary>Time-weighted price: a last-second pump only affects the seconds it actually lasted.</summary>
    public static decimal Average(ExchangeMarket market, long now, long window)
    {
        var history = market.Pools["goida"].History.OrderBy(p => p.At).ToArray();
        var start = now - window;
        var value = 20000m;
        var at = start;
        var integral = 0m;
        foreach (var point in history)
        {
            if (point.At > now) break;
            if (point.At <= start) { value = point.Price; continue; }
            integral += value * (point.At - at);
            at = point.At; value = point.Price;
        }
        integral += value * (now - at);
        return integral / window;
    }
}

public sealed record CryptoConversionRequest(Guid Operation, int Slot, int Profile, string Address, Guid WalletVersion,
    CryptoConversionPolicy Policy, double Roll, RecoveryExternal? Delivery = null);
public sealed record CryptoConversionResult(bool Won, long NextAt, long Balance, decimal Spot, decimal Average,
    double Chance, string Status, bool Applied = false);

public static partial class ExchangeOperations
{
    private sealed record ConversionReceipt(string Fingerprint, CryptoConversionResult Result);

    public static async Task<CryptoConversionResult> ConvertGoida(ServerDbContext db, Guid user,
        CryptoConversionRequest request, long now, CancellationToken cancel = default)
    {
        request.Policy.Validate();
        if (request.Operation == Guid.Empty || request.WalletVersion == Guid.Empty ||
            !double.IsFinite(request.Roll) || request.Roll is < 0 or >= 1) throw new ArgumentException("invalid_conversion");
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockMarket(db, cancel);
        await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var key = $"exchange:convert:{user:N}:{request.Operation:N}";
        var fingerprint = JsonSerializer.Serialize(request);
        var previous = await db.LagoonEconomyRecords.SingleOrDefaultAsync(r => r.Id == key, cancel);
        if (previous != null)
        {
            var receipt = JsonSerializer.Deserialize<ConversionReceipt>(previous.Data)!;
            if (receipt.Fingerprint != fingerprint) throw new InvalidOperationException("operation_mismatch");
            return receipt.Result with { Applied = false };
        }
        var profile = await db.Profile.SingleOrDefaultAsync(p => p.Preference.UserId == user && p.Slot == request.Slot, cancel);
        if (profile?.Id != request.Profile) throw new InvalidOperationException("character_changed");
        await CheckWalletVersion(db, request.Address, request.WalletVersion, cancel);
        var (owner, walletProfile) = await Recipient(db, request.Address, cancel);
        // All wallets of one source character share a cooldown, even across several machines.
        var cycleKey = $"exchange:converter-cycle:{owner.User:N}:{owner.Profile}";
        var cycle = await db.LagoonEconomyRecords.SingleOrDefaultAsync(r => r.Id == cycleKey, cancel);
        var next = cycle == null ? 0 : JsonSerializer.Deserialize<long>(cycle.Data);
        var (marketRow, market) = await Market(db, now, cancel);
        if (db.Entry(marketRow).State == EntityState.Added) marketRow.Data = JsonSerializer.Serialize(market);
        var (walletRow, wallet) = await Wallet(db, user, profile.Id, cancel, request.Address);
        if (db.Entry(walletRow).State == EntityState.Added) walletRow.Data = JsonSerializer.Serialize(wallet);
        var balance = wallet.GetValueOrDefault("goida");
        var average = CryptoConversionPolicy.Average(market, now, request.Policy.WindowMs);
        var chance = request.Policy.Chance(average);
        CryptoConversionResult result;
        if (next > now)
            result = new(false, next, balance, market.Spot("goida"), average, chance, "cooldown");
        else
        {
            next = checked(now + request.Policy.IntervalMs);
            if (cycle == null)
                db.LagoonEconomyRecords.Add(new() { Id = cycleKey, UserId = owner.User, Data = JsonSerializer.Serialize(next) });
            else cycle.Data = JsonSerializer.Serialize(next);
            var won = balance >= request.Policy.Units && request.Roll < chance;
            result = new(won, next, won ? balance - request.Policy.Units : balance, market.Spot("goida"), average,
                chance, won ? "converted" : balance < request.Policy.Units ? "insufficient_crypto" : "failed", true);
            if (won)
            {
                wallet["goida"] = result.Balance;
                walletRow.Data = JsonSerializer.Serialize(wallet);
                if (request.Delivery != null)
                    await CrashRecoveryOperations.ImportExternal(db, request.Delivery, user, profile.Id, cancel);
                Audit(db, user, profile, "crypto_convert", 0,
                    new(request.Operation, "goida", request.Policy.Units, request.Address, balance, result.Balance,
                        Rate: average, Payment: "telecrystal", WalletCharacter: walletProfile.CharacterName));
            }
        }
        db.LagoonEconomyRecords.Add(new() { Id = key, UserId = user,
            Data = JsonSerializer.Serialize(new ConversionReceipt(fingerprint, result)) });
        await db.SaveChangesAsync(cancel);
        await tx.CommitAsync(cancel);
        return result;
    }
}
