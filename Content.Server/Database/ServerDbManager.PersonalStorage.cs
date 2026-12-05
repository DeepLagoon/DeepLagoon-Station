using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public partial interface IServerDbManager
{
    Task<PersonalStorageAccount> GetPersonalStorageAsync(string scope, Guid run, Guid user, CancellationToken cancel = default);
    Task<PersonalStorageAccount> PurchasePersonalStorageAsync(string scope, Guid run, Guid user, int profile, Guid request, CancellationToken cancel = default);
    Task<PersonalStorageAccount> ExpandPersonalStorageAsync(string scope, Guid run, Guid user, Guid request, CancellationToken cancel = default);
    Task<PersonalStorageAccount> DepositPersonalStorageAsync(string scope, Guid run, Guid user, PersonalStorageSnapshot snapshot, RecoveryRemoval removal, CancellationToken cancel = default);
    Task<PersonalStorageSnapshot> BeginPersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, CancellationToken cancel = default);
    Task CompletePersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, int profile, RecoveryExternal? delivery, CancellationToken cancel = default, int invalidatedEntities = 0);
    Task CancelPersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, CancellationToken cancel = default);
    Task<bool> ClaimPersonalStorageBoxAsync(string scope, Guid run, Guid user, Guid claim, RecoveryRemoval? voucher = null, Guid delivery = default, CancellationToken cancel = default);
    Task<PersonalStorageAccount> RecordPaidPersonalStorageBoxAsync(string scope, Guid run, Guid user, Guid product, CancellationToken cancel = default);
    Task<bool> CleanupPersonalStorageAsync(string scope, CancellationToken cancel = default);
}

public sealed partial class ServerDbManager
{
    // These calls perform durable writes even for a catalog read (lazy crash transfer).
    // Keep SQL/JSON payload IO off the simulation thread with synchronous test DBs too.
    private Task<T> RunPersonalStorage<T>(Func<Task<T>> action) => _synchronous ? RunDbCommand(action) : Task.Run(() => RunDbCommand(action));
    private Task RunPersonalStorage(Func<Task> action) => _synchronous ? RunDbCommand(action) : Task.Run(() => RunDbCommand(action));
    public Task<PersonalStorageAccount> GetPersonalStorageAsync(string scope, Guid run, Guid user, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.GetPersonalStorageAsync(scope, run, user, cancel));
    public Task<PersonalStorageAccount> PurchasePersonalStorageAsync(string scope, Guid run, Guid user, int profile, Guid request, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.PurchasePersonalStorageAsync(scope, run, user, profile, request, cancel));
    public Task<PersonalStorageAccount> ExpandPersonalStorageAsync(string scope, Guid run, Guid user, Guid request, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.ExpandPersonalStorageAsync(scope, run, user, request, cancel));
    public Task<PersonalStorageAccount> DepositPersonalStorageAsync(string scope, Guid run, Guid user, PersonalStorageSnapshot snapshot, RecoveryRemoval removal, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.DepositPersonalStorageAsync(scope, run, user, snapshot, removal, cancel));
    public Task<PersonalStorageSnapshot> BeginPersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.BeginPersonalStorageWithdrawalAsync(scope, run, user, item, claim, cancel));
    public Task CompletePersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, int profile, RecoveryExternal? delivery, CancellationToken cancel = default, int invalidatedEntities = 0)
        => RunPersonalStorage(() => _db.CompletePersonalStorageWithdrawalAsync(scope, run, user, item, claim, profile, delivery, cancel, invalidatedEntities));
    public Task CancelPersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.CancelPersonalStorageWithdrawalAsync(scope, run, user, item, claim, cancel));
    public Task<bool> ClaimPersonalStorageBoxAsync(string scope, Guid run, Guid user, Guid claim, RecoveryRemoval? voucher = null, Guid delivery = default, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.ClaimPersonalStorageBoxAsync(scope, run, user, claim, voucher, delivery, cancel));
    public Task<PersonalStorageAccount> RecordPaidPersonalStorageBoxAsync(string scope, Guid run, Guid user, Guid product, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.RecordPaidPersonalStorageBoxAsync(scope, run, user, product, cancel));
    public Task<bool> CleanupPersonalStorageAsync(string scope, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.CleanupPersonalStorageAsync(scope, cancel));
}

public abstract partial class ServerDbBase
{
    public async Task<PersonalStorageAccount> GetPersonalStorageAsync(string scope, Guid run, Guid user, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.Get(db.DbContext, scope, run, user, cancel); }
    public async Task<PersonalStorageAccount> PurchasePersonalStorageAsync(string scope, Guid run, Guid user, int profile, Guid request, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.Purchase(db.DbContext, scope, run, user, profile, request, cancel); }
    public async Task<PersonalStorageAccount> ExpandPersonalStorageAsync(string scope, Guid run, Guid user, Guid request, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.Expand(db.DbContext, scope, run, user, request, cancel); }
    public async Task<PersonalStorageAccount> DepositPersonalStorageAsync(string scope, Guid run, Guid user, PersonalStorageSnapshot snapshot, RecoveryRemoval removal, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.Deposit(db.DbContext, scope, run, user, snapshot, removal, cancel); }
    public async Task<PersonalStorageSnapshot> BeginPersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.BeginWithdrawal(db.DbContext, scope, run, user, item, claim, cancel); }
    public async Task CompletePersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, int profile, RecoveryExternal? delivery, CancellationToken cancel = default, int invalidatedEntities = 0)
    { await using var db = await GetDb(cancel); await PersonalStorageOperations.CompleteWithdrawal(db.DbContext, scope, run, user, item, claim, profile, delivery, cancel, invalidatedEntities); }
    public async Task CancelPersonalStorageWithdrawalAsync(string scope, Guid run, Guid user, Guid item, Guid claim, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); await PersonalStorageOperations.CancelWithdrawal(db.DbContext, scope, run, user, item, claim, cancel); }
    public async Task<bool> ClaimPersonalStorageBoxAsync(string scope, Guid run, Guid user, Guid claim, RecoveryRemoval? voucher = null, Guid delivery = default, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.ClaimBoxDelivery(db.DbContext, scope, run, user, claim, voucher, cancel, delivery); }
    public async Task<PersonalStorageAccount> RecordPaidPersonalStorageBoxAsync(string scope, Guid run, Guid user, Guid product, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.RecordPaidBox(db.DbContext, scope, run, user, product, cancel); }
    public async Task<bool> CleanupPersonalStorageAsync(string scope, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.CleanupStep(db.DbContext, scope, cancel); }
}
