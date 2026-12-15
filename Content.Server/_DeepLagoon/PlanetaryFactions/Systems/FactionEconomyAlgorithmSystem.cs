using System;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class FactionEconomyAlgorithmSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FactionEconomyComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(EntityUid uid, FactionEconomyComponent component, MapInitEvent args)
    {
        foreach (var (resource, target) in component.TargetStock)
        {
            if (!component.Stock.ContainsKey(resource))
                component.Stock[resource] = Math.Max(0, target / 2);
            if (!component.MaxStock.ContainsKey(resource))
                component.MaxStock[resource] = Math.Max(target * 2, target + 1);
            if (!component.BasePrices.ContainsKey(resource))
                component.BasePrices[resource] = component.MinPrice;
        }
        component.NextUpdateTime = _timing.CurTime + component.UpdateInterval;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<FactionEconomyComponent>();
        while (q.MoveNext(out var uid, out var econ))
        {
            if (now < econ.NextUpdateTime) continue;
            econ.NextUpdateTime = now + econ.UpdateInterval;
            SimulatePassiveConsumption(econ);
            Dirty(uid, econ);
        }
    }

    public float GetSellToPlayerPrice(string resourceProtoId, FactionEconomyComponent economy)
    {
        if (!economy.BasePrices.TryGetValue(resourceProtoId, out var basePrice)) return 0f;
        var target = economy.TargetStock.TryGetValue(resourceProtoId, out var t) ? Math.Max(1, t) : 1;
        var current = economy.Stock.TryGetValue(resourceProtoId, out var c) ? Math.Max(0, c) : 0;
        var ratio = target / (float) (current + 1);
        var price = basePrice * MathF.Pow(ratio, economy.PriceExponent);
        if (float.IsNaN(price) || float.IsInfinity(price) || price < economy.MinPrice) price = economy.MinPrice;
        return price;
    }

    public float GetBuyFromPlayerPrice(string resourceProtoId, FactionEconomyComponent economy)
    {
        if (!CanBuyResourceFromPlayer(resourceProtoId, economy, out var sellPrice)) return 0f;
        return sellPrice * economy.AntiExploitSpread;
    }

    public bool CanBuyResourceFromPlayer(string resourceProtoId, FactionEconomyComponent economy, out float currentSellPrice)
    {
        currentSellPrice = 0f;
        if (economy.BuyWhitelist.Count > 0 && !economy.BuyWhitelist.Contains(resourceProtoId)) return false;
        if (!economy.BasePrices.ContainsKey(resourceProtoId)) return false;
        var current = economy.Stock.TryGetValue(resourceProtoId, out var c) ? Math.Max(0, c) : 0;
        var maxStock = economy.MaxStock.TryGetValue(resourceProtoId, out var max) ? max : int.MaxValue;
        if (current >= maxStock) return false;
        currentSellPrice = GetSellToPlayerPrice(resourceProtoId, economy);
        return currentSellPrice > 0f;
    }

    public BulkTradeQuote ApplyBuyFromPlayerBulk(string resourceProtoId, int count, FactionEconomyComponent economy)
    {
        if (count <= 0) return BulkTradeQuote.Empty(resourceProtoId);
        var accepted = 0;
        var total = 0f;
        for (var i = 0; i < count; i++)
        {
            var current = economy.Stock.TryGetValue(resourceProtoId, out var c) ? Math.Max(0, c) : 0;
            var maxStock = economy.MaxStock.TryGetValue(resourceProtoId, out var max) ? max : int.MaxValue;
            if (current >= maxStock) break;
            if (economy.BuyWhitelist.Count > 0 && !economy.BuyWhitelist.Contains(resourceProtoId)) break;
            var sellPrice = GetSellToPlayerPriceForStock(resourceProtoId, economy, current);
            if (sellPrice <= 0f) break;
            var unitBuyPrice = sellPrice * economy.AntiExploitSpread;
            if (unitBuyPrice <= 0f || economy.Credits < unitBuyPrice) break;
            economy.Credits -= unitBuyPrice;
            economy.Stock[resourceProtoId] = current + 1;
            total += unitBuyPrice;
            accepted++;
        }
        return new BulkTradeQuote(resourceProtoId, count, accepted, total, accepted > 0 ? total / accepted : 0f);
    }

    private static float GetSellToPlayerPriceForStock(string resourceProtoId, FactionEconomyComponent economy, int currentStock)
    {
        if (!economy.BasePrices.TryGetValue(resourceProtoId, out var basePrice)) return 0f;
        var target = economy.TargetStock.TryGetValue(resourceProtoId, out var t) ? Math.Max(1, t) : 1;
        var current = Math.Max(0, currentStock);
        var price = basePrice * MathF.Pow(target / (float) (current + 1), economy.PriceExponent);
        if (float.IsNaN(price) || float.IsInfinity(price) || price < economy.MinPrice) price = economy.MinPrice;
        return price;
    }

    private static void SimulatePassiveConsumption(FactionEconomyComponent economy)
    {
        foreach (var (resource, target) in economy.TargetStock)
        {
            if (target <= 0) continue;
            var current = economy.Stock.TryGetValue(resource, out var c) ? c : 0;
            if (current <= 0) continue;
            var consume = Math.Max(1, target / 100);
            economy.Stock[resource] = Math.Max(0, current - consume);
        }
    }
}

public readonly record struct BulkTradeQuote(string ResourceProtoId, int RequestedCount, int AcceptedCount, float TotalPrice, float UnitPrice)
{
    public static BulkTradeQuote Empty(string resourceProtoId) => new(resourceProtoId, 0, 0, 0f, 0f);
}
