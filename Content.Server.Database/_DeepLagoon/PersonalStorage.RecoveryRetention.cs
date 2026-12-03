using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public static partial class PersonalStorageOperations
{
    /// <summary>Reading/preparing a voucher is not delivery. Keep its original epoch through failed lobbies.</summary>
    private static async Task<Guid> PendingRecoveryOrigin(ServerDbContext db, string scope, Guid user,
        PersonalStorageAccount account, CancellationToken cancel)
    {
        async Task<string?> State(Guid run)
        {
            if (run == Guid.Empty) return null;
            var row = await Find(db, RunKey(scope, run), cancel);
            return row == null ? null : Read<RecoveryRun>(row).State;
        }
        var state = await State(account.Run);
        var originalRunCrashed = state == "crashed";
        var origin = originalRunCrashed || state == "delivery-pending" && account.PendingBoxClaim != Guid.Empty ? account.Run : account.RecoveryOrigin;
        if (origin != Guid.Empty && await State(origin) is not ("crashed" or "delivery-pending")) origin = Guid.Empty;
        var oldItemsPending = originalRunCrashed ? account.Catalog.Length > 0 :
            account.RecoveryItems?.Any(id => account.Catalog.Any(item => item.Id == id)) == true;
        if (origin != Guid.Empty && (oldItemsPending || account.PendingBoxClaim != Guid.Empty ||
            account.RecoveryBoxPending && (account.CrashVoucher || account.BoxDelivery != Guid.Empty) || originalRunCrashed && account.Purchased)) return origin;

        var headRow = await Find(db, ShipOwnerKey(scope, user), cancel);
        if (headRow == null) return Guid.Empty;
        var head = Read<RecoveryShipOwner>(headRow);
        if (head.Epoch != account.Epoch) return Guid.Empty;
        foreach (var id in head.Ships)
        {
            var row = await Find(db, ShipKey(scope, head.Epoch, id), cancel);
            if (row == null) continue;
            var model = Read<RecoveryShipModel>(row);
            if (model.Owner != user || model.State is "sold" or "deleted" or "parked" or "transferred") continue;
            if (await State(model.Run) == "crashed") return model.Run;
            if (origin != Guid.Empty && model.State is "voucher" or "redeeming") return origin;
        }
        if (origin != Guid.Empty && head.PendingCash.Length > 0) return origin;
        return Guid.Empty;
    }

    private static async Task<bool> MustRetainOwnerEpoch(ServerDbContext db, string scope, Guid user, long epoch, CancellationToken cancel)
    {
        var row = await Find(db, OwnerKey(scope, user), cancel);
        if (row == null) return false;
        var account = Read<PersonalStorageAccount>(row);
        if (account.Epoch != epoch) return false;
        var run = await Find(db, RunKey(scope, account.Run), cancel);
        if (run != null && Read<RecoveryRun>(run).State == "open") return true;
        return await PendingRecoveryOrigin(db, scope, user, account, cancel) != Guid.Empty;
    }
}
