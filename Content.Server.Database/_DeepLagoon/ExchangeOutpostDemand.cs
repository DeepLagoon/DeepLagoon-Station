using System;
using System.Collections.Generic;
using System.Linq;

namespace Content.Server.Database;

public sealed record OutpostCryptoPurchase(string Asset, long Units, long Cost, decimal Price, string Reason);

public sealed class ExchangeOutpostDemand
{
    public Guid Epoch { get; set; }
    public long At { get; set; }
    public int Active { get; set; }
    public long LastAuction { get; set; }
    public decimal Available { get; set; }
    public decimal Allocated { get; set; }
    public decimal Expired { get; set; }
    public long Spent { get; set; }
    public Dictionary<string, long> Consumed { get; set; } = new();

    public OutpostCryptoPurchase[] Sample(ExchangeMarket market, Guid epoch, long now, int active, long hourly)
    {
        if (active is < 0 or > 10000 || hourly is < 0 or > 100000) throw new ArgumentException("invalid_external_demand");
        if (now < At) return [];
        if (Epoch != epoch) { Epoch = epoch; At = LastAuction = now; Active = active; return []; }
        var elapsed = now - At;
        var rate = Math.Min(Active, active) * (decimal)hourly;
        if (elapsed is > 0 and <= 120000)
        {
            var credit = rate * elapsed / 3600000m;
            Allocated += credit;
            // Going AFK or an empty server pauses demand; it does not destroy earned reserves.
            if (rate > 0)
            {
                var retained = Math.Min(rate * 2, Available + credit);
                Expired += Available + credit - retained;
                Available = retained;
            }
        }
        At = now; Active = active;
        if (active == 0 || hourly == 0 || now - LastAuction < 1800000) return [];
        LastAuction = now;
        var purchases = new List<OutpostCryptoPurchase>();
        var budget = (long)decimal.Floor(Available);
        var favored = (int)(now / 1800000 % ExchangeMarket.Assets.Length);
        for (var index = 0; index < ExchangeMarket.Assets.Length; index++)
        {
            var asset = ExchangeMarket.Assets[index];
            var limit = budget * (index == favored ? 2 : 1) / 4;
            if (limit <= 1) continue;
            var average = CryptoConversionPolicy.Average(market, now, 1800000, asset.Id);
            var low = 0L; var high = Math.Min(ExchangeMarket.MaxOrderUnits, market.Pools[asset.Id].Tokens - 1);
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                var quote = market.Quote(asset.Id, middle);
                if (quote.BuyCost > 0 && quote.BuyCost <= limit &&
                    quote.BuyCost * (decimal)ExchangeMarket.UnitsPerCoin / middle <= average * 1.1m) low = middle;
                else high = middle - 1;
            }
            if (low == 0) continue;
            var order = market.Quote(asset.Id, low);
            market.Trade(asset.Id, low, true, order.BuyCost, 0, (long)decimal.Floor(Available), now);
            Available -= order.BuyCost; Spent = checked(Spent + order.BuyCost);
            Consumed[asset.Id] = checked(Consumed.GetValueOrDefault(asset.Id) + low);
            var reason = index == favored ? "external_contract" : "outpost_supply";
            purchases.Add(new(asset.Id, low, order.BuyCost,
                (order.BuyCost - order.BuyFee) * (decimal)ExchangeMarket.UnitsPerCoin / low, reason));
        }
        return purchases.ToArray();
    }
}
