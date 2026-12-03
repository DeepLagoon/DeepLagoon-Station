using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Content.Server.Database;

public static partial class PersonalStorageOperations
{
    private sealed record StorageGeneration(Guid Owner, long Epoch, int Keys = 0);
    private sealed record StorageEpoch(int Generations = 0, int Cursor = 0, int Page = 0, Guid[]? Runs = null, int RunCursor = 0)
    { [System.Text.Json.Serialization.JsonIgnore] public Guid[] RunIds => Runs ?? []; }
    private sealed record StorageKeys(string[] Keys);
    private sealed record StorageGenerations(Guid[] Generations);
    private const int CleanupPageSize = 64;
    private static string GenerationKey(string scope, Guid generation) => Prefix(scope) + "generation:" + generation.ToString("N");
    private static string KeyPage(string scope, Guid generation, int page) => GenerationKey(scope, generation) + ":keys:" + page;
    private static string EpochManifestKey(string scope, long epoch) => Prefix(scope) + "epoch:" + epoch;
    private static string EpochPage(string scope, long epoch, int page) => EpochManifestKey(scope, epoch) + ":owners:" + page;

    private static async Task<LagoonEconomyRecord?> Find(ServerDbContext db, string key, CancellationToken cancel)
    {
        var local = db.LagoonEconomyRecords.Local.FirstOrDefault(r => r.Id == key);
        if (local == null) return await db.LagoonEconomyRecords.SingleOrDefaultAsync(r => r.Id == key, cancel);
        if (db.Entry(local).State == EntityState.Unchanged) await db.Entry(local).ReloadAsync(cancel);
        return local;
    }

    /// <summary>Append only to one bounded manifest page in the same item/payment transaction.</summary>
    private static async Task TrackCleanupKey(ServerDbContext db, string scope, Guid user, Guid generation, string key, CancellationToken cancel)
    {
        var manifestKey = GenerationKey(scope, generation);
        var row = await Find(db, manifestKey, cancel);
        StorageGeneration manifest;
        if (row == null)
        {
            var owner = Read<PersonalStorageAccount>((await Find(db, OwnerKey(scope, user), cancel))!);
            if (owner.Generation != generation) throw new InvalidOperationException("storage_generation_mismatch");
            manifest = new(user, owner.Epoch);
            row = Row(manifestKey, user, manifest); db.LagoonEconomyRecords.Add(row);
            var epochKey = EpochManifestKey(scope, owner.Epoch);
            var epochRow = await Find(db, epochKey, cancel);
            var epoch = epochRow == null ? new StorageEpoch() : Read<StorageEpoch>(epochRow);
            var pageKey = EpochPage(scope, owner.Epoch, epoch.Generations / CleanupPageSize);
            var pageRow = await Find(db, pageKey, cancel);
            var page = pageRow == null ? [] : Read<StorageGenerations>(pageRow).Generations;
            var updated = new StorageGenerations([..page, generation]);
            if (pageRow == null) db.LagoonEconomyRecords.Add(Row(pageKey, Guid.Empty, updated)); else Set(pageRow, updated);
            epoch = epoch with { Generations = checked(epoch.Generations + 1) };
            if (epochRow == null) db.LagoonEconomyRecords.Add(Row(epochKey, Guid.Empty, epoch)); else Set(epochRow, epoch);
        }
        else manifest = Read<StorageGeneration>(row);
        var keysKey = KeyPage(scope, generation, manifest.Keys / CleanupPageSize);
        var keysRow = await Find(db, keysKey, cancel);
        var keys = keysRow == null ? [] : Read<StorageKeys>(keysRow).Keys;
        var next = new StorageKeys([..keys, key]);
        if (keysRow == null) db.LagoonEconomyRecords.Add(Row(keysKey, user, next)); else Set(keysRow, next);
        Set(row, manifest with { Keys = checked(manifest.Keys + 1) });
    }

    /// <summary>
    /// Retire at most one 64-key page from an ended epoch. Reaches offline accounts through known
    /// manifest PKs. Never scans the economy table or reads snapshot payloads. Persistent LC upgrades
    /// and the stable account head are deliberately outside these manifests.
    /// </summary>
    public static async Task<bool> CleanupStep(ServerDbContext db, string scope, CancellationToken cancel = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        var epochKey = EpochKey(scope);
        if (await db.LagoonEconomyRecords.Where(r => r.Id == epochKey)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.UserId, r => r.UserId), cancel) == 0) return false;
        var current = Read<long>((await Find(db, epochKey, cancel))!);
        var cursorKey = Prefix(scope) + "cleanup-cursor";
        var cursorRow = await Find(db, cursorKey, cancel);
        var epochId = cursorRow == null ? 0 : Read<long>(cursorRow);
        if (epochId >= current) return false;
        var manifestKey = EpochManifestKey(scope, epochId);
        var epochRow = await Find(db, manifestKey, cancel);
        var epoch = epochRow == null ? new StorageEpoch() : Read<StorageEpoch>(epochRow);
        if (epoch.Cursor >= epoch.Generations)
        {
            if (epoch.RunCursor < epoch.RunIds.Length)
            {
                var runKey = RunKey(scope, epoch.RunIds[epoch.RunCursor]);
                await db.LagoonEconomyRecords.Where(r => r.Id == runKey)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.UserId, r => r.UserId), cancel);
                var runRow = await Find(db, runKey, cancel);
                if (runRow != null && Read<RecoveryRun>(runRow) is { State: "crashed" } runState)
                    Set(runRow, runState with { HasPersonalStorage = false });
                Set(epochRow!, epoch with { RunCursor = epoch.RunCursor + 1 });
            }
            else
            {
                if (epochRow != null) db.LagoonEconomyRecords.Remove(epochRow);
                if (cursorRow == null) db.LagoonEconomyRecords.Add(Row(cursorKey, Guid.Empty, epochId + 1));
                else Set(cursorRow, checked(epochId + 1));
            }
        }
        else
        {
            var ownersPageKey = EpochPage(scope, epochId, epoch.Cursor / CleanupPageSize);
            var ownersRow = await Find(db, ownersPageKey, cancel) ?? throw new InvalidOperationException("storage_cleanup_index_missing");
            var generation = Read<StorageGenerations>(ownersRow).Generations[epoch.Cursor % CleanupPageSize];
            var generationRow = await Find(db, GenerationKey(scope, generation), cancel) ?? throw new InvalidOperationException("storage_cleanup_index_missing");
            var manifest = Read<StorageGeneration>(generationRow);
            if (manifest.Epoch != epochId) throw new InvalidOperationException("storage_cleanup_generation_mismatch");
            // A retained epoch may now contain a delivered, active shuttle. It is still live data.
            if (await MustRetainOwnerEpoch(db, scope, manifest.Owner, epochId, cancel)) return false;
            var keysKey = KeyPage(scope, generation, epoch.Page);
            var keysRow = await Find(db, keysKey, cancel) ?? throw new InvalidOperationException("storage_cleanup_index_missing");
            var keys = Read<StorageKeys>(keysRow).Keys;
            if (keys.Length > CleanupPageSize) throw new InvalidOperationException("storage_cleanup_page_too_large");
            var actualOwners = await db.LagoonEconomyRecords.AsNoTracking().Where(record => keys.Contains(record.Id))
                .Select(record => record.UserId).Distinct().ToListAsync(cancel);
            foreach (var owner in actualOwners.Where(owner => owner != Guid.Empty && owner != manifest.Owner))
                if (await MustRetainOwnerEpoch(db, scope, owner, epochId, cancel)) return false;
            await db.LagoonEconomyRecords.Where(r => keys.Contains(r.Id)).ExecuteDeleteAsync(cancel);
            db.LagoonEconomyRecords.Remove(keysRow);
            if ((epoch.Page + 1) * CleanupPageSize >= manifest.Keys)
            {
                db.LagoonEconomyRecords.Remove(generationRow);
                epoch = epoch with { Cursor = epoch.Cursor + 1, Page = 0 };
                if (epoch.Cursor % CleanupPageSize == 0 || epoch.Cursor == epoch.Generations)
                    db.LagoonEconomyRecords.Remove(ownersRow);
            }
            else epoch = epoch with { Page = epoch.Page + 1 };
            Set(epochRow!, epoch);
        }
        await db.SaveChangesAsync(cancel);
        await tx.CommitAsync(cancel);
        return true;
    }
}
