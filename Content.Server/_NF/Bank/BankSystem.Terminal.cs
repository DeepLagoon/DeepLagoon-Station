using Content.Server.Database;
using Content.Shared._NF.Bank.BUI;
using Content.Shared._NF.Bank.Components;
using Content.Shared.Preferences;
using Robust.Shared.Network;

namespace Content.Server._NF.Bank;

public sealed partial class BankSystem
{
    public bool TryGetTerminalBudget(SectorBankAccount account, long amount, out Guid epoch)
    {
        epoch = default;
        if (!TryComp(_sectorService.GetServiceEntity(), out SectorBankComponent? bank) ||
            !bank.Accounts.TryGetValue(account, out var info) || amount <= 0 || info.Balance > long.MaxValue - amount) return false;
        epoch = bank.TerminalPaymentEpoch;
        return true;
    }

    public bool TryCreditTerminalPayment(Guid invoice, SectorBankAccount account, long amount, Guid epoch = default)
    {
        if (!TryComp(_sectorService.GetServiceEntity(), out SectorBankComponent? bank)) return false;
        // A persisted terminal may carry an old paid invoice into a new round. Never credit that new budget again.
        if (epoch != Guid.Empty && epoch != bank.TerminalPaymentEpoch) return true;
        if (bank.TerminalPayments.Contains(invoice)) return true;
        if (!TrySectorDeposit(account, amount, LedgerEntryType.StationDepositOther, bank)) return false;
        bank.TerminalPayments.Add(invoice);
        return true;
    }

    public void PublishTerminalPayment(TerminalPaymentResult result)
    {
        if (result.Request.Currency != "spessos") return;
        Publish(result.Request.Sender, result.Request.SenderSlot, result.Request.SenderProfile);
        if (result.Request.Organization.Length == 0)
            Publish(result.Request.Recipient, result.Request.RecipientSlot, result.Request.RecipientProfile);
    }

    private void Publish(Guid user, int slot, int profileId)
    {
        var id = new NetUserId(user);
        // Never publish an old payment into a replacement character occupying the same slot.
        var lookup = _db.ReadTerminalBankBalanceAsync(user, slot);
        _tasks.BlockWaitOnTask(lookup);
        if (lookup.GetAwaiter().GetResult() is not { } latest || latest.Profile != profileId) return;
        if (!_prefsManager.TryGetCachedPreferences(id, out var prefs) ||
            !prefs.Characters.TryGetValue(slot, out var selected) || selected is not HumanoidCharacterProfile profile) return;
        if (_playerManager.TryGetSessionById(id, out var session)) PublishTransferBalance(session, slot, profile, latest.Balance);
        else UpdateConfirmedCachedBalance(id, slot, profile, latest.Balance);
    }
}
