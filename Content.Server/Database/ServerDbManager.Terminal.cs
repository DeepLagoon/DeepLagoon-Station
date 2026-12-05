using System.Threading;
using System.Threading.Tasks;
using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;

namespace Content.Server.Database;

public partial interface IServerDbManager
{
    Task<TerminalPaymentResult> PayTerminalAsync(TerminalPaymentRequest request, CancellationToken cancel = default);
    Task<TerminalBankBalance?> ReadTerminalBankBalanceAsync(Guid user, int slot);
}

public sealed record TerminalBankBalance(int Profile, long Balance);

public sealed partial class ServerDbManager
{
    public Task<TerminalPaymentResult> PayTerminalAsync(TerminalPaymentRequest request, CancellationToken cancel = default)
        => RunDbCommand(() => _db.PayTerminalAsync(request, cancel));
    public Task<TerminalBankBalance?> ReadTerminalBankBalanceAsync(Guid user, int slot)
        => RunDbCommand(() => _db.ReadTerminalBankBalanceAsync(user, slot));
}

public abstract partial class ServerDbBase
{
    public async Task<TerminalPaymentResult> PayTerminalAsync(TerminalPaymentRequest request, CancellationToken cancel = default)
    {
        await using var db = await GetDb(cancel);
        return await ExchangeOperations.PayTerminal(db.DbContext, request, cancel);
    }

    public async Task<TerminalBankBalance?> ReadTerminalBankBalanceAsync(Guid user, int slot)
    {
        await using var db = await GetDb();
        return await db.DbContext.Profile.AsNoTracking().Where(p => p.Preference.UserId == user && p.Slot == slot)
            .Select(p => new TerminalBankBalance(p.Id, p.BankBalance)).SingleOrDefaultAsync();
    }
}
