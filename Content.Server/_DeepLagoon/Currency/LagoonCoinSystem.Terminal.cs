using Content.Server.Database;
using Robust.Shared.Network;

namespace Content.Server._DeepLagoon.Currency;

public sealed partial class LagoonCoinSystem
{
    public async void PublishTerminalPayment(TerminalPaymentResult result)
    {
        try
        {
            foreach (var (user, delta) in new[] { (result.Request.Sender, -result.Request.Units), (result.Request.Recipient, result.Request.Units) })
            {
                var id = new NetUserId(user);
                var balance = await _db.GetLagoonCoinsAsync(id);
                SendBalance(id, balance);
                NotifyOperation(id, new(balance, delta, true), Loc.GetString("dl-terminal-lc-reason"));
            }
        }
        catch (Exception e) { Log.Warning($"Terminal LC balance publication deferred ({e.GetType().Name})."); }
    }
}
