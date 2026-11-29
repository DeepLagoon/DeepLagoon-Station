using Content.Server._DeepLagoon.Exchange;
using Content.Shared._DeepLagoon.Economy;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Economy;

public sealed partial class PlayerTradeSystem
{
    private static string MarketGroup(Content.Server.Database.TradeOffer offer) =>
        TradeCatalogue.GroupKey(offer.Prototype, offer.BuyOrder) + (offer.Currency == TradeCurrency.Spessos ? "" : ":" + offer.Currency);

    private ExchangeWalletBinding? MarketWallet(ICommonSession session, int profile, string currency, bool required = true, ExchangeWalletBinding? expected = null)
    {
        if (required && currency == TradeCurrency.Spessos) return null;
        if (_exchange.TryGetAuthenticatedWallet(session, out var wallet) && wallet.Profile == profile &&
            (!required || expected == wallet)) return wallet;
        if (required && currency != TradeCurrency.Spessos) throw new InvalidOperationException("wallet_locked");
        return null;
    }
}
