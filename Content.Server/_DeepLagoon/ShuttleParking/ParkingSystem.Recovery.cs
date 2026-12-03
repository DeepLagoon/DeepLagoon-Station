using System.Linq;
using System.Threading.Tasks;
using Content.Server._NF.Bank;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    private void ValidateRecoveryDeliveryOrigin(Context context, ParkingShuttleComponent ship, bool legacy)
    {
        if (!legacy) { ValidateParkingOrigin(context.Actor, ship); return; }
        if (!TryComp<BankCharacterComponent>(context.Actor, out var current) ||
            current.User != context.Session.UserId.UserId || ship.OwnerAccount != current.User || ship.ParkingProfile != current.Profile)
            throw new InvalidOperationException("Аккаунт или персонаж получателя старого сохранения изменился.");
    }

    private readonly Dictionary<(Guid User, int Old, int Current), Task<bool>> _parkingProfileRecovery = new();

    private Task<bool> CanAdoptParkingProfile(Context context, int source)
    {
        if (!TryComp<BankCharacterComponent>(context.Actor, out var current) || current.User != context.Session.UserId.UserId)
            return Task.FromResult(false);
        var key = (current.User, source, current.Profile);
        if (!_parkingProfileRecovery.TryGetValue(key, out var pending) || pending.IsFaulted || pending.IsCanceled ||
            pending.IsCompletedSuccessfully && !pending.GetAwaiter().GetResult())
            _parkingProfileRecovery[key] = pending = _database.CanReassignRecoveryProfile(current.User, source, current.Profile);
        return pending;
    }

    private bool AdoptsParkingProfile(Context context, int source) =>
        TryComp<BankCharacterComponent>(context.Actor, out var current) && current.User == context.Session.UserId.UserId &&
        _parkingProfileRecovery.TryGetValue((current.User, source, current.Profile), out var pending) &&
        pending.IsCompletedSuccessfully && pending.GetAwaiter().GetResult();

    private async Task PrepareParkingProfileRecovery(Context context)
    {
        if (!TryComp<BankCharacterComponent>(context.Actor, out var current)) return;
        foreach (var source in _freeParkingRecovered.Values.Where(snapshot => snapshot.Owner == current.User &&
                     snapshot.Profile > 0 && snapshot.Profile != current.Profile).Select(snapshot => snapshot.Profile).Distinct().ToArray())
            await CanAdoptParkingProfile(context, source);
    }

    private async Task<(StoredShuttle Ship, int SourceProfile, bool Legacy)> PrepareStoredParkingRecovery(Context context, StoredShuttle saved)
    {
        // Old snapshots may contain purchase provenance only in their saved root. Parse off-thread.
        var origin = await Task.Run(() => ParkingStore.ReadStoredOrigin(saved));
        var ship = saved with { PurchasedWithVoucher = origin.Voucher, OriginFaction = origin.Faction,
            OwnerProfile = origin.Profile, Vessel = origin.Vessel };
        if (!await CanAdoptParkingProfile(context, ship.OwnerProfile)) return (ship, origin.Profile, false);
        if (!TryComp<BankCharacterComponent>(context.Actor, out var current)) return (ship, origin.Profile, false);
        var legacy = ship.OwnerProfile == 0;
        if (legacy)
        {
            var proof = await Task.Run(() => ParkingStore.ReadStoredOwnership(saved));
            if (proof.Owner != current.User || proof.Identity != saved.Identity)
                throw new InvalidOperationException("Не подтверждён исходный аккаунт владельца старого сохранения.");
            // Explicitly authorized legacy recovery: missing faction/model access cannot strand
            // an account-owned snapshot. Bind future parking to the recipient's current origin.
            ship = ship with { OriginFaction = GetParkingOriginFaction(context.Actor) };
        }
        return (ship with { OwnerProfile = current.Profile }, origin.Profile, legacy);
    }
}
