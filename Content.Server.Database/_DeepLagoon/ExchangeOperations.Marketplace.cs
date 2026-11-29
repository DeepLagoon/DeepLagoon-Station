using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public static partial class ExchangeOperations
{
    // Marketplace callers already own the economy transaction. Lock the exchange before any account locks.
    public static Task LockMarketplaceCurrency(ServerDbContext db, CancellationToken cancel) => LockMarket(db, cancel);

    public static async Task MarketplaceCurrency(ServerDbContext db, Guid user, Profile actor, string asset,
        string address, long change, Guid? version, Guid operation, string kind, CancellationToken cancel)
    {
        if (!ExchangeMarket.Assets.Any(a => a.Id == asset)) throw new InvalidOperationException("invalid_currency");
        if (address.Length == 0 || change < 0 && version == null) throw new InvalidOperationException("wallet_locked");
        var (_, walletOwner) = await Recipient(db, address, cancel);
        if (version != null) await CheckWalletVersion(db, address, version, cancel);
        var (row, wallet) = await Wallet(db, user, actor.Id, cancel, address);
        var before = wallet.GetValueOrDefault(asset);
        var after = checked(before + change);
        if (after < 0) throw new InvalidOperationException("insufficient_crypto");
        wallet[asset] = after;
        row.Data = JsonSerializer.Serialize(wallet);
        Audit(db, user, actor, kind, 0,
            new(operation, asset, Math.Abs(change), address, before, after, WalletCharacter: walletOwner.CharacterName));
    }
}
