using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Content.Server.Database;

/// <summary>Ownership/catalog metadata only. Active grid/entity state never enters this ledger.</summary>
public sealed record RecoveryShipModel(Guid Identity, Guid Owner, int Profile, string Vessel, string Name,
    string? Faction, bool PurchasedWithVoucher, Guid ParkingIdentity, Guid Run, long Epoch = 0,
    string State = "active", Guid Claim = default, Guid Operation = default, long Revision = 0, int OriginalPrice = 0,
    Guid PreviousOwner = default);
public sealed record RecoveryShipOwner(long Epoch, Guid[] Ships, Guid[] PendingCash);
public sealed record RecoveryShipSale(Guid Operation, Guid Ship, Guid User, int Profile, long Amount, Guid Run,
    long Epoch, bool Cash, string State = "completed", string DeliveryHash = "");

public static partial class PersonalStorageOperations
{
    public static async Task<RecoveryShipModel[]> ReadCrashedShipModels(ServerDbContext db, string scope, Guid[] runs,
        CancellationToken cancel = default)
    {
        if (runs.Length == 0) return [];
        var prefix = Prefix(scope) + "ship:";
        var rows = await db.LagoonEconomyRecords.AsNoTracking().Where(row => row.Id.StartsWith(prefix)).ToArrayAsync(cancel);
        var crashed = runs.ToHashSet();
        return rows.Select(row => (Row: row, Model: Read<RecoveryShipModel>(row)))
            .Where(pair => pair.Row.UserId == pair.Model.Owner && crashed.Contains(pair.Model.Run) &&
                pair.Model.State is "active" or "parked" or "voucher" or "redeeming")
            .Select(pair => pair.Model).ToArray();
    }

    private static string ShipOwnerKey(string scope, Guid user) => Prefix(scope) + "ships:" + user.ToString("N");
    private static string ShipKey(string scope, long epoch, Guid id) => Prefix(scope) + "ship:" + epoch + ":" + id.ToString("N");
    private static string SaleKey(string scope, Guid id) => Prefix(scope) + "ship-sale:" + id.ToString("N");

    private static async Task<(LagoonEconomyRecord Row, RecoveryShipOwner Head)> ShipOwner(
        ServerDbContext db, string scope, Guid user, long epoch, CancellationToken cancel)
    {
        var key = ShipOwnerKey(scope, user);
        var row = await Find(db, key, cancel);
        var head = row == null ? new RecoveryShipOwner(epoch, [], []) : Read<RecoveryShipOwner>(row);
        if (head.Epoch != epoch) head = new(epoch, [], []);
        if (row == null) { row = Row(key, user, head); db.LagoonEconomyRecords.Add(row); }
        else Set(row, head);
        return (row, head);
    }

    public static async Task<RecoveryShipModel> RegisterShip(ServerDbContext db, string scope, Guid run,
        RecoveryShipModel request, CancellationToken cancel = default)
    {
        if (request.Identity == Guid.Empty || request.Owner == Guid.Empty || request.Profile <= 0 || request.Run != run ||
            request.Vessel.Length is < 1 or > 128 || request.Name.Length > 256 || request.Revision <= 0)
            throw new InvalidOperationException("storage_invalid_ship");
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel);
        await AccountCurrencyOperations.LockAccount(db, request.Owner, cancel);
        if (!await db.Profile.AnyAsync(p => p.Id == request.Profile && p.Preference.UserId == request.Owner, cancel))
            throw new InvalidOperationException("storage_invalid_ship");
        var (_, account) = await Account(db, scope, run, request.Owner, cancel);
        var crossEpochTransfer = false;
        // A crash-retained owner may still use the old epoch. Retire that exact identity before
        // creating the new owner's current-epoch model; otherwise both heads could claim it.
        if (request.PreviousOwner != Guid.Empty && request.PreviousOwner != request.Owner)
        {
            var previousHeadRow = await Find(db, ShipOwnerKey(scope, request.PreviousOwner), cancel);
            if (previousHeadRow != null)
            {
                var previousHead = Read<RecoveryShipOwner>(previousHeadRow);
                if (previousHead.Epoch != account.Epoch)
                {
                    var previousRow = await Find(db, ShipKey(scope, previousHead.Epoch, request.Identity), cancel);
                    if (previousRow != null && Read<RecoveryShipModel>(previousRow) is { } previousModel && previousModel.Owner == request.PreviousOwner &&
                        previousHead.Ships.Contains(request.Identity) && previousModel.State is not ("sold" or "deleted" or "transferred"))
                    {
                        crossEpochTransfer = true;
                        Set(previousRow, previousModel with { State = "transferred" });
                        Set(previousHeadRow, previousHead with { Ships = previousHead.Ships.Where(id => id != request.Identity).ToArray() });
                    }
                }
            }
        }
        var key = ShipKey(scope, account.Epoch, request.Identity);
        var row = await Find(db, key, cancel);
        var previous = row == null ? null : Read<RecoveryShipModel>(row);
        if (previous?.State == "transferred" && !crossEpochTransfer) return previous;
        if (previous != null && previous.Run == run && previous.State is "sold" or "deleted") return previous;
        if (previous is { Run: var oldRun } && oldRun == run && previous.Revision >= request.Revision && !crossEpochTransfer) return previous;
        if (previous is { Owner: var oldOwner } && oldOwner != request.Owner)
        {
            var (oldRow, oldHead) = await ShipOwner(db, scope, oldOwner, account.Epoch, cancel);
            Set(oldRow, oldHead with { Ships = oldHead.Ships.Where(id => id != request.Identity).ToArray() });
        }
        var (ownerRow, owner) = await ShipOwner(db, scope, request.Owner, account.Epoch, cancel);
        if (!owner.Ships.Contains(request.Identity)) Set(ownerRow, owner with { Ships = [..owner.Ships, request.Identity] });
        var model = request with { Epoch = account.Epoch, State = "active", Claim = Guid.Empty, Operation = Guid.Empty, PreviousOwner = Guid.Empty };
        if (row == null)
        {
            db.LagoonEconomyRecords.Add(Row(key, request.Owner, model));
            await TrackCleanupKey(db, scope, request.Owner, account.Generation, key, cancel);
        }
        else { row.UserId = request.Owner; Set(row, model); }
        // The model voucher replaces the old paid-ship refund, including the invoice-before-first-snapshot window.
        await CrashRecoveryOperations.RemoveInTransaction(db, new(scope, run, [request.Identity]), cancel);
        await KeepCrashRun(db, scope, run, cancel);
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
        return model;
    }

    public static async Task<RecoveryShipModel[]> GetShips(ServerDbContext db, string scope, Guid run, Guid user,
        Guid[] durableParkedIdentities, CancellationToken cancel = default, Guid[]? retiredIdentities = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel);
        await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var (ownerRow, owner) = await ShipOwner(db, scope, user, account.Epoch, cancel);
        var result = new System.Collections.Generic.List<RecoveryShipModel>();
        var parked = durableParkedIdentities.ToHashSet();
        var retired = (retiredIdentities ?? []).ToHashSet();
        parked.Remove(Guid.Empty);
        foreach (var id in owner.Ships)
        {
            var row = await Find(db, ShipKey(scope, account.Epoch, id), cancel);
            if (row == null) continue;
            var model = Read<RecoveryShipModel>(row);
            if (model.Owner != user || model.Epoch != account.Epoch || model.State is "deleted" or "sold" or "transferred") continue;
            if (retired.Contains(model.ParkingIdentity))
            { Set(row, model with { State = "sold", Claim = Guid.Empty, Operation = Guid.Empty }); continue; }
            if (parked.Contains(model.ParkingIdentity))
                model = model with { State = "parked", Run = run, Claim = Guid.Empty, Operation = Guid.Empty,
                    Revision = model.Run == run ? model.Revision : 0 };
            else if (model.Run != run)
            {
                var previous = await db.LagoonEconomyRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Id == RunKey(scope, model.Run), cancel);
                var retainedVoucher = false;
                if (account.RecoveryOrigin != Guid.Empty && model.State is "voucher" or "redeeming")
                {
                    var origin = await Find(db, RunKey(scope, account.RecoveryOrigin), cancel);
                    retainedVoucher = origin != null && Read<RecoveryRun>(origin).State == "crashed";
                }
                if ((previous == null || Read<RecoveryRun>(previous).State != "crashed") && !retainedVoucher) continue;
                if (model.State is "active" or "redeeming" or "voucher" or "parked")
                    model = model with { Run = run, State = "voucher", Claim = Guid.NewGuid(), Operation = Guid.Empty, Revision = 0 };
            }
            Set(row, model); result.Add(model);
        }
        Set(ownerRow, owner with { Ships = result.Select(m => m.Identity).ToArray() });
        if (result.Count > 0 || owner.PendingCash.Length > 0) await KeepCrashRun(db, scope, run, cancel);
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
        return result.ToArray();
    }

    public static async Task ChangeShipState(ServerDbContext db, string scope, Guid run, Guid user, Guid identity,
        string state, long revision, CancellationToken cancel = default)
    {
        if (state is not ("active" or "parked" or "deleted")) throw new ArgumentException("storage_invalid_ship_state");
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel); await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var row = await Find(db, ShipKey(scope, account.Epoch, identity), cancel);
        if (row == null && state == "deleted")
        {
            var key = ShipKey(scope, account.Epoch, identity);
            db.LagoonEconomyRecords.Add(Row(key, user, new RecoveryShipModel(identity, user, 0, "", "", null,
                false, Guid.Empty, run, account.Epoch, "deleted", Revision: revision)));
            await TrackCleanupKey(db, scope, user, account.Generation, key, cancel);
        }
        else if (row != null)
        {
            var model = Read<RecoveryShipModel>(row);
            if (model.Owner == user && (model.Run != run || revision > model.Revision) && model.State is not ("sold" or "deleted" or "transferred") &&
                (model.State != "redeeming" || state == "deleted"))
            {
                Set(row, model with { State = state, Run = run, Revision = revision });
                if (state == "deleted")
                {
                    var (headRow, head) = await ShipOwner(db, scope, user, account.Epoch, cancel);
                    Set(headRow, head with { Ships = head.Ships.Where(id => id != identity).ToArray() });
                }
            }
        }
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
    }

    public static async Task<RecoveryShipModel> BeginShipRedemption(ServerDbContext db, string scope, Guid run,
        Guid user, Guid identity, Guid claim, Guid operation, RecoveryRemoval voucher, CancellationToken cancel = default)
    {
        if (claim == Guid.Empty || operation == Guid.Empty || voucher.Run != run || voucher.Scope != scope || voucher.Items.Length != 1)
            throw new InvalidOperationException("storage_invalid_voucher");
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel); await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var row = await Find(db, ShipKey(scope, account.Epoch, identity), cancel) ?? throw new InvalidOperationException("storage_invalid_voucher");
        var model = Read<RecoveryShipModel>(row);
        if (model.Owner != user || model.Run != run || model.Claim != claim ||
            model.State != "voucher" && !(model.State == "redeeming" && model.Operation == operation))
            throw new InvalidOperationException("storage_invalid_voucher");
        model = model with { State = "redeeming", Operation = operation };
        Set(row, model); await CrashRecoveryOperations.RemoveInTransaction(db, voucher, cancel);
        await KeepCrashRun(db, scope, run, cancel);
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
        return model;
    }

    public static async Task FinishShipRedemption(ServerDbContext db, string scope, Guid run, Guid user,
        Guid identity, Guid operation, Guid newParkingIdentity, bool publish, CancellationToken cancel = default, int profile = 0)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel); await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var row = await Find(db, ShipKey(scope, account.Epoch, identity), cancel) ?? throw new InvalidOperationException("storage_invalid_voucher");
        var model = Read<RecoveryShipModel>(row);
        if (model.Owner != user || model.Run != run || model.Operation != operation || model.State is not ("redeeming" or "active" or "voucher" or "deleted"))
            throw new InvalidOperationException("storage_invalid_voucher");
        // A real published grid may be destroyed while this commit acknowledgement is in flight.
        // Its durable revocation wins; completing the same delivery never resurrects that model.
        if (model.State == "deleted") { await tx.CommitAsync(cancel); return; }
        if (model.State == "redeeming")
        {
            if (publish && profile > 0 && !await db.Profile.AnyAsync(p => p.Id == profile && p.Preference.UserId == user, cancel))
                throw new InvalidOperationException("storage_invalid_ship");
            Set(row, publish ? model with { State = "active", Claim = Guid.Empty, ParkingIdentity = newParkingIdentity,
                    Profile = profile > 0 ? profile : model.Profile }
                : model with { State = "voucher" });
        }
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
    }

    public static async Task<RecoveryShipSale> SellShip(ServerDbContext db, string scope, Guid run, Guid user, int profile,
        Guid identity, Guid expectedOwner, long amount, Guid operation, bool cash, CancellationToken cancel = default)
    {
        if (operation == Guid.Empty || expectedOwner != user || amount is < 0 or > int.MaxValue) throw new InvalidOperationException("storage_invalid_sale");
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel); await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var receiptKey = SaleKey(scope, operation);
        var receipt = new RecoveryShipSale(operation, identity, user, profile, amount, run, account.Epoch, cash,
            cash && amount > 0 ? "cash-pending" : "completed");
        var old = await Find(db, receiptKey, cancel);
        if (old != null)
        {
            var previous = Read<RecoveryShipSale>(old);
            if (previous with { State = receipt.State, DeliveryHash = "" } != receipt) throw new InvalidOperationException("storage_request_reused");
            return previous;
        }
        var shipRow = await Find(db, ShipKey(scope, account.Epoch, identity), cancel) ?? throw new InvalidOperationException("storage_invalid_ship");
        var model = Read<RecoveryShipModel>(shipRow);
        if (model.Owner != expectedOwner || model.Run != run || model.State != "active") throw new InvalidOperationException("storage_invalid_ship");
        var character = await db.Profile.SingleAsync(p => p.Id == profile && p.Preference.UserId == user, cancel);
        if (!cash && amount > 0)
        {
            character.BankBalance = checked(character.BankBalance + amount);
            BankFinancialOperation.Record(db, user, character, amount, "shipyard_sale");
        }
        Set(shipRow, model with { State = "sold", Claim = Guid.Empty, Operation = operation });
        var (sourceRow, source) = await ShipOwner(db, scope, model.Owner, account.Epoch, cancel);
        Set(sourceRow, source with { Ships = source.Ships.Where(id => id != identity).ToArray() });
        if (cash && amount > 0)
        {
            var (cashRow, cashHead) = await ShipOwner(db, scope, user, account.Epoch, cancel);
            Set(cashRow, cashHead with { PendingCash = [..cashHead.PendingCash, operation] });
            await KeepCrashRun(db, scope, run, cancel);
        }
        db.LagoonEconomyRecords.Add(Row(receiptKey, user, receipt));
        await TrackCleanupKey(db, scope, user, account.Generation, receiptKey, cancel);
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
        return receipt;
    }

    public static async Task<RecoveryShipSale[]> PendingShipCash(ServerDbContext db, string scope, Guid run, Guid user, CancellationToken cancel = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel); await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var (_, owner) = await ShipOwner(db, scope, user, account.Epoch, cancel);
        var result = new System.Collections.Generic.List<RecoveryShipSale>();
        foreach (var id in owner.PendingCash)
        {
            var row = await Find(db, SaleKey(scope, id), cancel);
            if (row != null && Read<RecoveryShipSale>(row) is { State: "cash-pending" } sale && sale.User == user && sale.Epoch == account.Epoch)
                result.Add(sale);
        }
        if (result.Count > 0) await KeepCrashRun(db, scope, run, cancel);
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
        return result.ToArray();
    }

    public static async Task CompleteShipCash(ServerDbContext db, string scope, Guid run, Guid user, Guid operation,
        RecoveryExternal delivery, CancellationToken cancel = default)
    {
        if (delivery.Run != run || delivery.Scope != scope) throw new InvalidOperationException("storage_invalid_recovery");
        await using var tx = await db.Database.BeginTransactionAsync(cancel);
        await LockRun(db, scope, run, cancel); await AccountCurrencyOperations.LockAccount(db, user, cancel);
        var (_, account) = await Account(db, scope, run, user, cancel);
        var row = await Find(db, SaleKey(scope, operation), cancel) ?? throw new InvalidOperationException("storage_invalid_sale");
        var sale = Read<RecoveryShipSale>(row); var fingerprint = Hash(JsonSerializer.Serialize(delivery));
        if (sale.User != user || sale.Epoch != account.Epoch || !sale.Cash ||
            sale.State != "cash-pending" && !(sale.State == "completed" && sale.DeliveryHash == fingerprint))
            throw new InvalidOperationException("storage_invalid_sale");
        if (sale.State == "cash-pending")
        {
            await CrashRecoveryOperations.ImportExternal(db, delivery, user, sale.Profile, cancel);
            Set(row, sale with { State = "completed", DeliveryHash = fingerprint });
            var (headRow, head) = await ShipOwner(db, scope, user, account.Epoch, cancel);
            Set(headRow, head with { PendingCash = head.PendingCash.Where(id => id != operation).ToArray() });
        }
        await db.SaveChangesAsync(cancel); await tx.CommitAsync(cancel);
    }
}
