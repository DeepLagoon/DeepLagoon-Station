using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Content.Server.Database;

public static partial class ExchangeOperations
{
    public static async Task<OutpostCryptoPurchase[]> SampleOutposts(ServerDbContext db, Guid epoch, long now,
        int active, long hourly, int round, CancellationToken cancel = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockMarket(db, cancel);
        var (marketRow, market) = await Market(db, now, cancel);
        const string key = "exchange:outpost-demand:v1";
        var row = await db.LagoonEconomyRecords.SingleOrDefaultAsync(r => r.Id == key, cancel);
        var state = row == null ? new ExchangeOutpostDemand() : JsonSerializer.Deserialize<ExchangeOutpostDemand>(row.Data)!;
        var purchases = state.Sample(market, epoch, now, active, hourly);
        foreach (var purchase in purchases)
        {
            var id = Guid.NewGuid();
            db.BankFinancialOperations.Add(new BankFinancialOperation
            {
                TransactionId = id, CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(now).UtcDateTime,
                Kind = "crypto_outpost_purchase", Amount = purchase.Cost, UserId = Guid.Empty,
                Character = "Снабжение аванпостов", Balance = (long)decimal.Floor(state.Available),
            });
            var details = new ExchangeAudit(id, purchase.Asset, purchase.Units, "OUTPOST", 0, purchase.Units,
                Rate: purchase.Price, Payment: "external_budget", WalletCharacter: purchase.Reason)
                { Denomination = ExchangeMarket.UnitsPerCoin };
            db.LagoonEconomyRecords.Add(new() { Id = AuditPrefix + id.ToString("N"), Data = JsonSerializer.Serialize(details) });
            db.LagoonEconomyRecords.Add(new() { Id = $"exchange:outpost-trade:{round}:{id:N}",
                Data = JsonSerializer.Serialize(new { Round = round, At = now, Purchase = purchase }) });
        }
        if (row == null) { row = new() { Id = key }; db.LagoonEconomyRecords.Add(row); }
        row.Data = JsonSerializer.Serialize(state); marketRow.Data = JsonSerializer.Serialize(market);
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
        return purchases;
    }
}
