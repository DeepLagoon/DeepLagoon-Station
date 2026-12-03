using System.Linq;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Components;
using Content.Shared.Follower.Components;
using Content.Shared.Ghost;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    /// <summary>Read-only preflight; an admin cleanup cannot manufacture ownership or purchase provenance.</summary>
    internal string? AdministrativeParkingBlocker(EntityUid grid)
    {
        if (TerminatingOrDeleted(grid) || !TryComp<ParkingShuttleComponent>(grid, out var ship)) return "missing_parking_provenance";
        if (ship.Parked || MetaData(grid).EntityPaused || IsParkingStagingGrid(grid)) return "already_parked_or_staging";
        if (ship.OwnerAccount == Guid.Empty || ship.Identity == Guid.Empty || _activeShips.GetValueOrDefault(ship.Identity) != grid) return "invalid_active_ownership_registry";
        if (ship.ParkingProfile <= 0 || string.IsNullOrEmpty(ship.OriginFaction)) return "missing_original_profile_or_faction";
        if (ship.PurchasedWithVoucher || TryComp<ShuttleDeedComponent>(grid, out var deed) && deed.PurchasedWithVoucher) return "voucher_parking_prohibited";
        if (TryComp<ShipOwnershipComponent>(grid, out var ownership) && ownership.OwnerUserId.UserId != ship.OwnerAccount) return "conflicting_owner";
        return _busy.Contains(ship.OwnerAccount) || IsShipyardRepairing(grid) || HasComp<FTLComponent>(grid) ? "owner_busy_FTL_or_repair" : null;
    }

    internal void ParkForAdministrativeCleanup(EntityUid grid, EntityUid station)
    {
        if (AdministrativeParkingBlocker(grid) is { } blocker) throw new InvalidOperationException(blocker);
        if (!HasComp<StationDataComponent>(station)) throw new InvalidOperationException("destination_has_no_station");
        if (Descendants(grid).Any(uid => uid != grid && (HasComp<ActorComponent>(uid) || HasComp<MobStateComponent>(uid) || HasComp<GhostComponent>(uid) ||
            TryComp<MindContainerComponent>(uid, out var mind) && mind.HasMind))) throw new InvalidOperationException("occupants_still_aboard");
        var ship = Comp<ParkingShuttleComponent>(grid);
        if (!_busy.Add(ship.OwnerAccount)) throw new InvalidOperationException("owner_busy");
        try
        {
            var cards = AllEntityQuery<ShuttleDeedComponent, IdCardComponent>();
            while (cards.MoveNext(out var card, out var deed, out _)) if (deed.ShuttleUid == grid) RememberFreeParkingCard(grid, card);
            RememberFreeParkingCard(grid);
            ParkShuttle(grid, station, ship.ParkingCharacter);
            if (!ship.Parked || !_parkingMaps.TryGetValue(grid, out var map) || Transform(grid).MapUid != map || !HasComp<MapComponent>(map))
                throw new InvalidOperationException("parking_postcondition_failed");
            ship.AutoParkingNoticePending = true;
        }
        finally { _busy.Remove(ship.OwnerAccount); }
    }

    internal void MoveForAdministrativeCleanup(EntityUid passenger, EntityCoordinates destination)
    {
        if (TryComp<FollowerComponent>(passenger, out var follower) && Exists(follower.Following)) _follower.StopFollowingEntity(passenger, follower.Following);
        if (!ReleaseParkingPassenger(passenger)) throw new InvalidOperationException("cannot_release_passenger");
        MoveParkingPassenger(passenger, destination);
    }
}
