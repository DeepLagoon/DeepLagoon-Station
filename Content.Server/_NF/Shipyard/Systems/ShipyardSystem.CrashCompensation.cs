using Content.Server._DeepLagoon.PersonalStorage;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.Database;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Shuttles.Events;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared.Access.Components;
using Content.Shared.Doors.Components;
using Content.Server.Storage.Components;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Player;
using Content.Server.StationEvents.Components;
using Content.Shared.Tag;
using System.Linq;
using Content.Server._Mono.ShipRepair;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    /// <summary>Bounded setup on the private paused stock model, before authorizing publication.</summary>
    public IEnumerable<bool> PrepareCrashCompensationSteps(EntityUid grid, EntityUid actor, EntityUid console, RecoveryShipModel model, VesselPrototype vessel)
    {
        var identity = EnsureComp<RecoveryShipIdentityComponent>(grid);
        identity.Identity = model.Identity; identity.Account = model.Owner; identity.Profile = model.Profile; identity.InFlight = true;
        EnsureComp<VesselComponent>(grid).VesselId = model.Vessel;
        EntityManager.AddComponents(grid, vessel.AddComponents);
        EnsureComp<TagComponent>(grid); _tagSystem.TryAddTags(grid, vessel.Tags);
        if (vessel.RequireCrew || vessel.Classes.Contains(VesselClass.Capital) || _tagSystem.HasTag(grid, CrewedShuttleTag))
            EnsureComp<CrewedShuttleComponent>(grid);
        EnsureComp<LinkedLifecycleGridParentComponent>(grid);
        EnsureComp<Content.Server._DeepLagoon.Economy.PurchasedCapitalComponent>(grid).Paid = model.PurchasedWithVoucher ? 0 : model.OriginalPrice;
        _metaData.SetEntityName(grid, model.Name);
        var card = Spawn("PassengerIDCard", new Robust.Shared.Map.EntityCoordinates(grid, 0, 0));
        identity.DeedCard = card;
        var owner = Name(actor).Trim();
        var cardDeed = EnsureComp<ShuttleDeedComponent>(card);
        AssignShuttleDeedProperties(cardDeed, grid, model.Name, owner, model.PurchasedWithVoucher);
        cardDeed.DeedHolder = card;
        AssignShuttleDeedProperties(EnsureComp<ShuttleDeedComponent>(grid), grid, model.Name, owner, model.PurchasedWithVoucher);
        if (TryComp<ShipyardConsoleComponent>(console, out var terminal))
            _accessSystem.TrySetTags(card, terminal.NewAccessLevels);
        var pending = new Stack<EntityUid>(); pending.Push(grid);
        // var cloakInstalled = false;
        while (pending.TryPop(out var uid))
        {
            if (TerminatingOrDeleted(grid) || TerminatingOrDeleted(uid)) throw new InvalidOperationException("storage_run_closed");
            if (HasComp<DoorComponent>(uid) || HasComp<EntityStorageComponent>(uid)) EnsureComp<ShipAccessReaderComponent>(uid);
            if (HasComp<ShuttleConsoleComponent>(uid))
            {
                var consoleLock = EnsureComp<ShuttleConsoleLockComponent>(uid);
                _shuttleConsoleLock.SetShuttleId(uid, grid.ToString(), consoleLock);
            }
            // if (vessel.InstallCloakingConsole && !cloakInstalled && HasComp<IFFConsoleComponent>(uid) && Prototype(uid)?.ID == "ComputerIFF")
            // {
            //     var replacement = Spawn("ComputerIFFSyndicate", Transform(uid).Coordinates);
            //     _transform.SetLocalRotation(replacement, Transform(uid).LocalRotation);
            //     // Fixed stock console, on our private map: remove it before rebuilding the
            //     // blueprint, without retaining a live child enumerator across this deletion.
            //     Del(uid); cloakInstalled = true;
            //     yield return true;
            //     continue;
            // }
            var children = Transform(uid).ChildEnumerator; var snapshot = new List<EntityUid>();
            while (children.MoveNext(out var child)) snapshot.Add(child);
            foreach (var child in snapshot) pending.Push(child);
            yield return true;
        }
        EnsureComp<FTLLockComponent>(grid);
        Get<ShuttleConsoleSystem>().ToggleFTLLock(grid, new List<NetEntity>(), true);
        foreach (var step in EntityManager.System<ShipRepairSystem>().GenerateRepairDataSteps(grid)) yield return step;
        foreach (var step in EntityManager.System<ParkingSystem>().RegisterCrashCompensationSteps(grid, actor, model)) yield return step;
        identity.SetupComplete = true;
    }

    public void CompleteCrashCompensation(EntityUid grid, EntityUid actor, EntityUid console, RecoveryShipModel model, VesselPrototype vessel)
    {
        var identity = Comp<RecoveryShipIdentityComponent>(grid);
        if (!identity.SetupComplete) throw new InvalidOperationException("storage_invalid_ship");
        if (identity.PublicationComplete) return;
        if (_station.GetOwningStation(grid) == null) RegisterParkingStation(grid);
        if (TryComp<ActorComponent>(actor, out var session)) _shipOwnership.RegisterShipOwnership(grid, session.PlayerSession);
        RemComp<ParkingStagingSnapshotComponent>(grid);
        var purchased = new ShipyardShuttlePurchaseEvent(grid, actor, model.PurchasedWithVoucher);
        RaiseLocalEvent(purchased);
        if (identity.DeedCard is { } card && !TerminatingOrDeleted(card)) _transform.DropNextTo(card, actor);
        identity.PublicationComplete = true;
    }
}
