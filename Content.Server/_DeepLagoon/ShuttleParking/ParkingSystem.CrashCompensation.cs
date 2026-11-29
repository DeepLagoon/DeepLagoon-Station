using Content.Server._DeepLagoon.PersonalStorage;
using Content.Server.Database;
using Content.Shared._Crescent.ShipShields;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    /// <summary>Stock model provenance in bounded steps; the compensated active grid is never saved.</summary>
    public IEnumerable<bool> RegisterCrashCompensationSteps(EntityUid grid, EntityUid actor, RecoveryShipModel model)
    {
        EnsureComp<ParkingStagingSnapshotComponent>(grid);
        var data = EnsureComp<ParkingShuttleComponent>(grid);
        data.Identity = Guid.NewGuid(); data.OwnerAccount = model.Owner; data.OriginalPrice = model.OriginalPrice;
        data.Vessel = model.Vessel; data.OwnerName = Name(actor); data.PurchasedWithVoucher = model.PurchasedWithVoucher;
        data.OriginFaction = model.Faction; data.ParkingProfile = model.Profile;
        if (TryComp<Content.Server._DeepLagoon.CrashRecovery.RecoveryBodyComponent>(actor, out var body)) data.ParkingCharacter = body.Slot;
        data.OriginalItems.Clear(); data.EquipmentBaselineRecorded = true;
        var pending = new Stack<EntityUid>(); pending.Push(grid); var shieldDamage = -1f;
        while (pending.TryPop(out var entity))
        {
            if (TerminatingOrDeleted(grid) || TerminatingOrDeleted(entity)) throw new InvalidOperationException("storage_run_closed");
            if (IsSnapshotEntity(entity))
            {
                var original = EnsureComp<ParkingOriginalComponent>(entity);
                original.Shuttle = data.Identity; original.Identity = Guid.NewGuid();
                original.BaselinePrototype = Prototype(entity)?.ID; data.OriginalItems[original.Identity] = entity;
            }
            if (TryComp<ShipShieldEmitterComponent>(entity, out var shield) && shield.DamageLimit > shieldDamage)
            { shieldDamage = shield.DamageLimit; data.OriginalShieldPrototype = Prototype(entity)?.ID; }
            var children = Transform(entity).ChildEnumerator; var snapshot = new List<EntityUid>();
            while (children.MoveNext(out var child)) snapshot.Add(child);
            foreach (var child in snapshot) pending.Push(child);
            yield return true;
        }
        _activeShips[data.Identity] = grid;
        foreach (var step in CaptureRepairProvenanceSteps(grid)) yield return step;
    }
}
