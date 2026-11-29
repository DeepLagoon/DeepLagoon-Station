using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public static partial class EconomyOperations
{
    private static string MarketMoney(long units, string currency) => currency == "spessos" ? $"{units:N0} спессо" :
        $"{units / (decimal) ExchangeMarket.UnitsPerCoin:0.###} {ExchangeMarket.Assets.FirstOrDefault(a => a.Id == currency)?.Symbol ?? currency}";

    private static async Task PayMarketSale(ServerDbContext db, Guid user, Profile buyer, Profile seller, TradeOffer offer,
        string? walletAddress, Guid? walletVersion, Guid operation, long price, CancellationToken cancel)
    {
        if (offer.Currency == "spessos")
        {
            if (buyer.BankBalance < price) throw new InvalidOperationException("insufficient_spessos");
            buyer.BankBalance -= price;
            seller.BankBalance = checked(seller.BankBalance + price);
            BankFinancialOperation.Record(db, user, buyer, price, "market_purchase");
            BankFinancialOperation.Record(db, offer.User, seller, price, "market_sale");
            return;
        }
        await ExchangeOperations.MarketplaceCurrency(db, user, buyer, offer.Currency, walletAddress ?? "", -price,
            walletVersion ?? throw new InvalidOperationException("wallet_locked"), operation, "crypto_market_purchase", cancel);
        await ExchangeOperations.MarketplaceCurrency(db, offer.User, seller, offer.Currency, offer.WalletAddress, price,
            null, operation, "crypto_market_sale", cancel);
    }
}
