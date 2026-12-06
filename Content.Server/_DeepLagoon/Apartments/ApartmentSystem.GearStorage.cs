using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Shared._DeepLagoon.Apartments;
using Content.Shared.Hands.Components;
using Content.Shared.Inventory;
using Robust.Shared.Containers;
using Robust.Shared.Map;

namespace Content.Server._DeepLagoon.Apartments;

public sealed partial class ApartmentSystem
{
    private bool _flushingResidentialCargo;
    private sealed class CargoReturnStage
    {
        public required Instance Apartment;
        public required EntityUid Buffer;
        public bool Committed;
    }

    private IEnumerable<GearDeposit> ResidentialDeposits() => _residentialGear.Values.Distinct();

    private Instance? LoadedGearHome(ApartmentGearHome home) => _instances.Values.Concat(_retiring)
        .FirstOrDefault(room => room.Owner == home.Owner && room.Template.ID == home.Template &&
            !TerminatingOrDeleted(room.Grid) && !EntityManager.IsQueuedForDeletion(room.Grid));

    private bool HasPendingCargoReturn(Instance room) => ResidentialDeposits().Any(gear => gear.CargoReturn?.Apartment == room);

    private List<EntityUid> ResidentialCargo(GearDeposit equipment)
    {
        var cargo = new HashSet<EntityUid>();
        // Inspect every owned kit part, including parts handed to somebody else or stowed off-grid.
        foreach (var kit in equipment.TemporaryGear)
        {
            if (!Exists(kit)) continue;
            var children = Transform(kit).ChildEnumerator;
            while (children.MoveNext(out var child))
                if (!HasComp<ApartmentChameleonGearComponent>(child) &&
                    !HasComp<Robust.Shared.Audio.Components.AudioComponent>(child)) cargo.Add(child);
        }
        if (Exists(equipment.Body) && (HasComp<ApartmentHubComponent>(Transform(equipment.Body).GridUid) ||
            HasComp<ApartmentGridComponent>(Transform(equipment.Body).GridUid)))
        {
            if (TryComp<InventoryComponent>(equipment.Body, out var inventory))
                foreach (var slot in inventory.Slots)
                    if (_inventory.TryGetSlotEntity(equipment.Body, slot.Name, out var item) &&
                        !HasComp<ApartmentChameleonGearComponent>(item.Value)) cargo.Add(item.Value);
            if (TryComp<HandsComponent>(equipment.Body, out var hands))
                foreach (var hand in hands.Hands.Values)
                    if (hand.HeldEntity is { } item && !HasComp<ApartmentChameleonGearComponent>(item)) cargo.Add(item);
        }
        return cargo.ToList();
    }

    internal bool ResidentialReturnNeedsSave(EntityUid body) => FindResidentialGear(body) is { } equipment &&
        (equipment.CargoReturn != null || equipment.Home != null && ResidentialCargo(equipment).Count > 0);

    internal Task<bool> PrepareResidentialReturn(EntityUid body)
    {
        var equipment = FindResidentialGear(body);
        return equipment == null ? Task.FromResult(true) : BeginCargoReturn(equipment);
    }

    private Task<bool> BeginCargoReturn(GearDeposit equipment)
    {
        if (equipment.HomeReturnTask is { IsCompleted: false } running) return running;
        return equipment.HomeReturnTask = SaveResidentialCargo(equipment);
    }

    private bool ReadyForGearCleanup(GearDeposit equipment)
    {
        if (equipment.CargoReturn == null && (equipment.Home == null || ResidentialCargo(equipment).Count == 0)) return true;
        if (equipment.HomeReturnTask is { IsCompleted: false }) return false;
        if (_timing.RealTime >= equipment.ReturnRetryAt) _ = BeginCargoReturn(equipment);
        return equipment.CargoReturn == null && ResidentialCargo(equipment).Count == 0;
    }

    private async Task<bool> SaveResidentialCargo(GearDeposit equipment)
    {
        try
        {
            if (equipment.CargoReturn == null)
            {
                if (equipment.Home is not { } home || ResidentialCargo(equipment).Count == 0) return true;
                // A queued old grid has already committed its snapshot. The normal position
                // allocator reserves that grid until deletion, so loading its replacement is safe.
                var room = LoadedGearHome(home);
                if (room == null)
                {
                    EnsureMaps();
                    if (!_flushingResidentialCargo && _instances.Count + _retiring.Count >= Math.Max(1, _config.GetCVar(ApartmentCVars.LoadedLimit)))
                        throw new InvalidOperationException("Apartment return is waiting for a free loaded-apartment slot.");
                    var snapshot = Store.LoadSnapshot(home.Owner.UserId, home.Template)
                        ?? throw new InvalidOperationException("The apartment's saved home is unavailable.");
                    room = RestoreApartment(home.Owner, Template(home.Template), snapshot.Layout, snapshot);
                    // This is a delivery destination, independent of the owner's currently selected template.
                    _retiring.Add(room);
                    RefreshActivity(room);
                    room.IdleSince = _timing.RealTime - TimeSpan.FromSeconds(Math.Max(1, _config.GetCVar(ApartmentCVars.EmptyTimeout)));
                }
                RestoreStowedKits(room);
                var buffer = Spawn(null, ArrivalCoordinates(room, false));
                EnsureComp<ApartmentReturnBufferComponent>(buffer);
                _containers.EnsureContainer<Container>(buffer, "apartment-return");
                equipment.CargoReturn = new() { Apartment = room, Buffer = buffer };
                RegisterKitEscrow(buffer, equipment);
            }
            var stage = equipment.CargoReturn;
            if (!Exists(stage.Apartment.Grid) || !Exists(stage.Buffer))
                throw new InvalidOperationException("The pending apartment return destination disappeared.");
            if (!stage.Committed)
            {
                var storage = _containers.EnsureContainer<Container>(stage.Buffer, "apartment-return");
                foreach (var item in ResidentialCargo(equipment))
                {
                    // Insert owns the move. Failed/partial moves remain in the kit or in this protected buffer.
                    if (!_containers.Insert(item, storage, force: true))
                        throw new InvalidOperationException("Cannot stage residential contents; source retained.");
                }
                if (!await SaveApartmentAsync(stage.Apartment, ApartmentSaveReason.Delivery))
                    throw new InvalidOperationException("Apartment return snapshot was not committed.");
                stage.Committed = true;
                EntityManager.System<CrashRecoverySystem>().Persisted(ApartmentEntities(stage.Buffer).ToArray());
            }
            SpillReturnBuffer(stage.Buffer, stage.Apartment);
            equipment.CargoReturn = null;
            equipment.ReturnRetryAt = TimeSpan.Zero;
            return true;
        }
        catch (Exception error)
        {
            equipment.ReturnRetryAt = _timing.RealTime + SaveRetryDelay;
            Log.Error($"Residential contents retained for retry after return save failed: {error}");
            return false;
        }
    }

    private void RegisterKitEscrow(EntityUid escrow, GearDeposit equipment)
    {
        var recovery = EntityManager.System<CrashRecoverySystem>();
        recovery.RegisterEscrow(escrow, equipment.Body);
        // The independent original-gear container retains the immutable owner after body deletion.
        if (equipment.Escrow is { } original && TryComp<RecoveryEscrowComponent>(original.Owner, out var owner) &&
            TryComp<RecoveryEscrowComponent>(escrow, out var target))
        { target.User = owner.User; target.Profile = owner.Profile; }
    }

    private void SpillReturnBuffer(EntityUid buffer, Instance room)
    {
        if (!TryComp<ContainerManagerComponent>(buffer, out var manager))
            throw new InvalidOperationException("Saved apartment return buffer has no containers.");
        foreach (var container in manager.Containers.Values)
        foreach (var item in container.ContainedEntities.ToArray())
            if (!_containers.Remove(item, container, force: true, destination: ArrivalCoordinates(room, false)))
                throw new InvalidOperationException("Cannot publish returned contents; saved buffer retained.");
        Del(buffer);
    }

    private void RestoreReturnBuffers(Instance room)
    {
        foreach (var buffer in ApartmentEntities(room.Grid).Where(entity => HasComp<ApartmentReturnBufferComponent>(entity)).ToArray())
            if (Exists(buffer)) SpillReturnBuffer(buffer, room);
    }

    private void StowApartmentKits(Instance room)
    {
        var home = new ApartmentGearHome(room.Owner, room.Template.ID);
        // Only top-level kit parts move; their nested purchases and internal storage layout stay intact.
        var roots = ApartmentEntities(room.Grid).Where(item => HasComp<ApartmentChameleonGearComponent>(item) &&
            !HasComp<ApartmentChameleonGearComponent>(Transform(item).ParentUid)).ToArray();
        foreach (var root in roots)
        {
            if (!Exists(root)) continue;
            var equipment = ResidentialDeposits().FirstOrDefault(gear => gear.TemporaryGear.Contains(root));
            if (equipment == null) throw new InvalidOperationException("Unowned temporary kit prevents apartment deletion.");
            if (equipment.KitEscrow == null)
            {
                var holder = Spawn(null, new EntityCoordinates(_escrowMap, Vector2.Zero));
                equipment.KitEscrow = _containers.EnsureContainer<Container>(holder, "apartment-kit");
                RegisterKitEscrow(holder, equipment);
            }
            var coordinates = _transform.ToCoordinates(room.Grid, _transform.GetMapCoordinates(root));
            var rotation = Transform(root).LocalRotation;
            foreach (var item in ApartmentEntities(root).Prepend(root))
                if (TryComp<ApartmentChameleonGearComponent>(item, out var kit)) kit.Stowed = true;
            if (!_containers.Insert(root, equipment.KitEscrow, force: true))
                throw new InvalidOperationException("Cannot stow temporary kit; apartment retained.");
            equipment.StowedKits[root] = (home, coordinates.Position, rotation);
        }
    }

    private void RestoreStowedKits(Instance room)
    {
        var home = new ApartmentGearHome(room.Owner, room.Template.ID);
        foreach (var equipment in ResidentialDeposits().ToArray())
        {
            foreach (var (root, placement) in equipment.StowedKits.ToArray())
            {
                if (!Exists(root)) { equipment.StowedKits.Remove(root); continue; }
                if (placement.Home != home) continue;
                var destination = new EntityCoordinates(room.Grid, placement.Position);
                if (equipment.KitEscrow == null || !_containers.Remove(root, equipment.KitEscrow, force: true, destination: destination))
                    throw new InvalidOperationException("Cannot restore stowed apartment kit.");
                _transform.SetLocalRotation(root, placement.Rotation);
                foreach (var item in ApartmentEntities(root).Prepend(root))
                    if (TryComp<ApartmentChameleonGearComponent>(item, out var kit)) kit.Stowed = false;
                equipment.StowedKits.Remove(root);
            }
            foreach (var item in equipment.TemporaryGear)
                if (TryComp<ApartmentChameleonGearComponent>(item, out var kit) && kit.Home == home)
                {
                    kit.Grid = room.Grid;
                    kit.ReturnCoordinates = ArrivalCoordinates(room, false);
                }
        }
    }

    private void FlushResidentialCargo()
    {
        _flushingResidentialCargo = true;
        try
        {
            foreach (var equipment in ResidentialDeposits().ToArray())
            {
                if (equipment.CargoReturn == null && (equipment.Home == null || ResidentialCargo(equipment).Count == 0)) continue;
                var home = equipment.Home;
                _persistenceTasks.BlockWaitOnTask(BeginCargoReturn(equipment));
                // Lifecycle flushing processes one empty home at a time. Do not retain all
                // transiently loaded homes until the end of a large round/shutdown batch.
                if (home is not { } target || LoadedGearHome(target) is not { Frozen: true } room ||
                    HasPendingCargoReturn(room) || _visits.Values.Any(visit => visit.Apartment == room)) continue;
                _persistenceTasks.BlockWaitOnTask(MaintainApartment(room, true));
                if (_unloading.Contains(room) && Exists(room.Grid)) Del(room.Grid);
            }
        }
        finally { _flushingResidentialCargo = false; }
    }
}
