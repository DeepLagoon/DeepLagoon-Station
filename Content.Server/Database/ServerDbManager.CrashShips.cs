using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public partial interface IServerDbManager
{
    Task<RecoveryShipModel> RegisterCrashShipAsync(string scope, Guid run, RecoveryShipModel model, CancellationToken cancel = default);
    Task<RecoveryShipModel[]> GetCrashShipsAsync(string scope, Guid run, Guid user, Guid[] parked, CancellationToken cancel = default, Guid[]? retired = null);
    Task ChangeCrashShipStateAsync(string scope, Guid run, Guid user, Guid ship, string state, long revision, CancellationToken cancel = default);
    Task<RecoveryShipModel> BeginCrashShipRedemptionAsync(string scope, Guid run, Guid user, Guid ship, Guid claim, Guid operation, RecoveryRemoval voucher, CancellationToken cancel = default);
    Task FinishCrashShipRedemptionAsync(string scope, Guid run, Guid user, Guid ship, Guid operation, Guid parking, bool published, CancellationToken cancel = default, int profile = 0);
    Task<RecoveryShipSale> SellCrashShipAsync(string scope, Guid run, Guid user, int profile, Guid ship, Guid owner, long amount, Guid operation, bool cash, CancellationToken cancel = default);
    Task<RecoveryShipSale[]> PendingCrashShipCashAsync(string scope, Guid run, Guid user, CancellationToken cancel = default);
    Task CompleteCrashShipCashAsync(string scope, Guid run, Guid user, Guid operation, RecoveryExternal delivery, CancellationToken cancel = default);
}

public sealed partial class ServerDbManager
{
    public Task<RecoveryShipModel> RegisterCrashShipAsync(string scope, Guid run, RecoveryShipModel model, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.RegisterCrashShipAsync(scope, run, model, cancel));
    public Task<RecoveryShipModel[]> GetCrashShipsAsync(string scope, Guid run, Guid user, Guid[] parked, CancellationToken cancel = default, Guid[]? retired = null)
        => RunPersonalStorage(() => _db.GetCrashShipsAsync(scope, run, user, parked, cancel, retired));
    public Task ChangeCrashShipStateAsync(string scope, Guid run, Guid user, Guid ship, string state, long revision, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.ChangeCrashShipStateAsync(scope, run, user, ship, state, revision, cancel));
    public Task<RecoveryShipModel> BeginCrashShipRedemptionAsync(string scope, Guid run, Guid user, Guid ship, Guid claim, Guid operation, RecoveryRemoval voucher, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.BeginCrashShipRedemptionAsync(scope, run, user, ship, claim, operation, voucher, cancel));
    public Task FinishCrashShipRedemptionAsync(string scope, Guid run, Guid user, Guid ship, Guid operation, Guid parking, bool published, CancellationToken cancel = default, int profile = 0)
        => RunPersonalStorage(() => _db.FinishCrashShipRedemptionAsync(scope, run, user, ship, operation, parking, published, cancel, profile));
    public Task<RecoveryShipSale> SellCrashShipAsync(string scope, Guid run, Guid user, int profile, Guid ship, Guid owner, long amount, Guid operation, bool cash, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.SellCrashShipAsync(scope, run, user, profile, ship, owner, amount, operation, cash, cancel));
    public Task<RecoveryShipSale[]> PendingCrashShipCashAsync(string scope, Guid run, Guid user, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.PendingCrashShipCashAsync(scope, run, user, cancel));
    public Task CompleteCrashShipCashAsync(string scope, Guid run, Guid user, Guid operation, RecoveryExternal delivery, CancellationToken cancel = default)
        => RunPersonalStorage(() => _db.CompleteCrashShipCashAsync(scope, run, user, operation, delivery, cancel));
}

public abstract partial class ServerDbBase
{
    public async Task<RecoveryShipModel> RegisterCrashShipAsync(string scope, Guid run, RecoveryShipModel model, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.RegisterShip(db.DbContext, scope, run, model, cancel); }
    public async Task<RecoveryShipModel[]> GetCrashShipsAsync(string scope, Guid run, Guid user, Guid[] parked, CancellationToken cancel = default, Guid[]? retired = null)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.GetShips(db.DbContext, scope, run, user, parked, cancel, retired); }
    public async Task ChangeCrashShipStateAsync(string scope, Guid run, Guid user, Guid ship, string state, long revision, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); await PersonalStorageOperations.ChangeShipState(db.DbContext, scope, run, user, ship, state, revision, cancel); }
    public async Task<RecoveryShipModel> BeginCrashShipRedemptionAsync(string scope, Guid run, Guid user, Guid ship, Guid claim, Guid operation, RecoveryRemoval voucher, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.BeginShipRedemption(db.DbContext, scope, run, user, ship, claim, operation, voucher, cancel); }
    public async Task FinishCrashShipRedemptionAsync(string scope, Guid run, Guid user, Guid ship, Guid operation, Guid parking, bool published, CancellationToken cancel = default, int profile = 0)
    { await using var db = await GetDb(cancel); await PersonalStorageOperations.FinishShipRedemption(db.DbContext, scope, run, user, ship, operation, parking, published, cancel, profile); }
    public async Task<RecoveryShipSale> SellCrashShipAsync(string scope, Guid run, Guid user, int profile, Guid ship, Guid owner, long amount, Guid operation, bool cash, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.SellShip(db.DbContext, scope, run, user, profile, ship, owner, amount, operation, cash, cancel); }
    public async Task<RecoveryShipSale[]> PendingCrashShipCashAsync(string scope, Guid run, Guid user, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); return await PersonalStorageOperations.PendingShipCash(db.DbContext, scope, run, user, cancel); }
    public async Task CompleteCrashShipCashAsync(string scope, Guid run, Guid user, Guid operation, RecoveryExternal delivery, CancellationToken cancel = default)
    { await using var db = await GetDb(cancel); await PersonalStorageOperations.CompleteShipCash(db.DbContext, scope, run, user, operation, delivery, cancel); }
}
