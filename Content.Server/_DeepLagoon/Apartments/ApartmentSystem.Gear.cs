using System.Linq;
using Content.Server._NF.CryoSleep;
using Content.Shared._DeepLagoon.Apartments;
using Content.Shared.Storage;
using Content.Shared.Mind.Components;
using Robust.Shared.Map;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;

namespace Content.Server._DeepLagoon.Apartments;

public sealed partial class ApartmentSystem
{
    [Dependency] private MetaDataSystem _gearMetadata = default!;
    private readonly HashSet<EntityUid> _escapedChameleonGear = new();
    [Dependency] private Content.Server.Clothing.Systems.ChameleonClothingSystem _apartmentChameleon = default!;

    private void OnResidentCryosleep(EntityUid uid, ApartmentResidentComponent component, CryosleepEnterEvent args)
    {
        var entry = _visits.FirstOrDefault(pair => pair.Value.Body == uid);
        if (entry.Value is not { } visit)
            return;

        // Cryosleep preserves the body on a paused map instead of deleting it.
        // End the visit without moving the stored body. A hub visitor keeps its
        // deposit until crossing a gate or waking directly outside the residential zone.
        if (!visit.Equipment.Residential) RestoreGear(visit.Equipment);
        _visits.Remove(entry.Key);
        _editors.Remove(entry.Key);
        RemComp<ApartmentResidentComponent>(uid);
        RefreshActivity(visit.Apartment);
    }

    private GearDeposit NewGearDeposit(EntityUid body, bool residential) => new()
    {
        Body = body,
        Mind = TryComp<MindContainerComponent>(body, out var mind) ? mind.Mind : null,
        Residential = residential,
    };

    private GearDeposit? FindResidentialGear(EntityUid body)
    {
        if (_residentialGear.TryGetValue(body, out var current)) return current;
        if (!TryComp<MindContainerComponent>(body, out var mind) || mind.Mind == null) return null;
        // A body change can continue this character's visit, but cannot take a living body's deposit.
        var old = _residentialGear.FirstOrDefault(pair => Deleted(pair.Key) && pair.Value.Mind == mind.Mind);
        if (old.Value == null) return null;
        _residentialGear.Remove(old.Key);
        old.Value.Body = body;
        _residentialGear[body] = old.Value;
        return old.Value;
    }

    private void SetGearRefuge(GearDeposit equipment, Instance apartment, EntityCoordinates coordinates)
    {
        equipment.Home = new(apartment.Owner, apartment.Template.ID);
        RestoreStowedKits(apartment);
        foreach (var item in equipment.TemporaryGear)
        {
            if (!TryComp<ApartmentChameleonGearComponent>(item, out var gear)) continue;
            gear.Grid = apartment.Grid;
            gear.Home = equipment.Home;
            gear.ReturnCoordinates = coordinates;
        }
    }

    private void MaintainResidentialGear()
    {
        foreach (var equipment in _residentialGear.Values.ToArray())
            if (Deleted(equipment.Body) && ReadyForGearCleanup(equipment)) RemoveChameleonGear(equipment);
        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is not { } body || !Exists(body) || MetaData(body).EntityPaused ||
                HasComp<ApartmentResidentComponent>(body) || HasComp<ApartmentTripPendingComponent>(body) ||
                !TryComp<MobStateComponent>(body, out var mob) || mob.CurrentState != MobState.Alive ||
                HasComp<ApartmentHubComponent>(Transform(body).GridUid) || HasComp<ApartmentGridComponent>(Transform(body).GridUid)) continue;
            // Cryostorage may wake this exact character directly at an outpost, bypassing a hub gate.
            if (FindResidentialGear(body) is not { } equipment) continue;
            if (!ReadyForGearCleanup(equipment)) continue;
            RestoreGear(equipment);
            _residentialGear.Remove(body);
        }
    }

    /// <summary>The gate is the only normal equipment boundary for the residential hub.</summary>
    internal string? TravelWithResidentialGear(EntityUid body, EntityCoordinates arrival, bool entering)
    {
        var equipment = FindResidentialGear(body);
        if (!entering)
        {
            if (equipment == null)
            {
                // Crash recovery waits outside the residential zone before publishing its delivery.
                RelocateApartmentPassenger(body, arrival);
                return null;
            }
            if (equipment.Escrow == null ||
                !equipment.Escrow.ContainedEntities.ToHashSet().SetEquals(equipment.Gear.Select(entry => entry.Item)) ||
                equipment.Gear.Any(entry => !Exists(entry.Item)))
                return "Не удалось проверить сохранённое снаряжение. Переход отменён; обратитесь к администратору.";
            var from = Transform(body).Coordinates;
            try
            {
                ReturnResidentialBelongings(equipment);
                // Force-remove every root before moving the body. Roll back a rejected removal as a group.
                var released = new List<EntityUid>();
                foreach (var entry in equipment.Gear)
                {
                    if (!_containers.Remove(entry.Item, equipment.Escrow!, force: true, destination: from))
                    {
                        foreach (var item in released) _containers.Insert(item, equipment.Escrow!, force: true);
                        return "Не удалось выдать снаряжение. Переход отменён, вещи остаются на хранении.";
                    }
                    released.Add(entry.Item);
                }
                RelocateApartmentPassenger(body, arrival);
                RestoreGear(equipment);
                _residentialGear.Remove(body);
                return null;
            }
            catch (Exception error)
            {
                // Keep the deposit and its manifest available for recovery instead of deleting the escrow.
                Log.Error($"Residential gear return failed for {body}: {error}");
                return "Не удалось завершить выдачу снаряжения. Обратитесь к администратору.";
            }
        }
        if (equipment != null)
            return "Предыдущее снаряжение ещё хранится. Обратитесь к администратору.";
        EnsureMaps();
        equipment = NewGearDeposit(body, true);
        var original = Transform(body).Coordinates;
        try
        {
            DepositGear(equipment);
            RelocateApartmentPassenger(body, arrival);
            IssueChameleonGear(equipment);
            _residentialGear.Add(body, equipment);
            return null;
        }
        catch (Exception error)
        {
            Log.Error($"Residential gear deposit failed for {body}: {error}");
            RelocateApartmentPassenger(body, original);
            RestoreGear(equipment);
            return "Переход отменён, снаряжение возвращено.";
        }
    }

    private void ReturnResidentialBelongings(GearDeposit equipment)
    {
        // Non-kit equipment and hand cargo acquired at home must not leave with the temporary kit.
        var refuge = equipment.Home is { } home ? LoadedGearHome(home) : null;
        var destination = refuge != null ? ArrivalCoordinates(refuge, false) : Transform(equipment.Body).Coordinates;
        var carried = new HashSet<EntityUid>();
        if (TryComp<Content.Shared.Inventory.InventoryComponent>(equipment.Body, out var inventory))
            foreach (var slot in inventory.Slots)
                if (_inventory.TryGetSlotEntity(equipment.Body, slot.Name, out var item)) carried.Add(item.Value);
        if (TryComp<Content.Shared.Hands.Components.HandsComponent>(equipment.Body, out var hands))
            foreach (var hand in hands.Hands.Values)
                if (hand.HeldEntity is { } item) carried.Add(item);
        foreach (var item in carried)
        {
            if (HasComp<ApartmentChameleonGearComponent>(item)) continue;
            if (!_containers.TryGetContainingContainer(item, out var container) ||
                !_containers.Remove(item, container, force: true, destination: destination))
                throw new InvalidOperationException("Cannot return residential belongings.");
        }
    }

    private void IssueChameleonGear(GearDeposit visit)
    {
        // Use the uplink product itself so the apartment kit stays in sync with it.
        var backpack = Spawn("ClothingBackpackChameleonFill", Transform(visit.Body).Coordinates);
        visit.TemporaryGear.Add(backpack);
        foreach (var item in ApartmentEntities(backpack))
            visit.TemporaryGear.Add(item);
        foreach (var item in visit.TemporaryGear)
        {
            var gear = EnsureComp<ApartmentChameleonGearComponent>(item);
            gear.Grid = Transform(visit.Body).GridUid ?? EntityUid.Invalid;
            gear.Residential = visit.Residential;
            gear.Home = visit.Home;
            gear.ReturnCoordinates = Transform(visit.Body).Coordinates;
            _gearMetadata.AddFlag(item, MetaDataFlags.ExtraTransformEvents);
        }

        var storage = Comp<StorageComponent>(backpack).Container;
        foreach (var (prototype, slot) in new[]
        {
            ("ClothingUniformJumpsuitChameleon", "jumpsuit"), ("ClothingShoesChameleon", "shoes"),
            ("ClothingHeadsetChameleon", "ears"), ("ChameleonPDA", "id"),
            ("ClothingHandsChameleon", "gloves"), ("ClothingOuterChameleon", "outerClothing"),
            ("ClothingNeckChameleon", "neck"), ("ClothingMaskGasChameleon", "mask"),
            ("ClothingHeadHatChameleon", "head"), ("ClothingEyesChameleon", "eyes"),
        })
        {
            if (!visit.ClothingAppearances.TryGetValue(slot, out var appearance))
                continue;
            var item = storage.ContainedEntities.Single(uid => MetaData(uid).EntityPrototype?.ID == prototype);
            _apartmentChameleon.CopyAppearance(item, appearance);
        }
        if (visit.ClothingAppearances.TryGetValue("back", out var backpackAppearance))
            _apartmentChameleon.CopyAppearance(backpack, backpackAppearance);
        foreach (var (prototype, slot) in new[]
        {
            ("ClothingUniformJumpsuitChameleon", "jumpsuit"),
            ("ClothingShoesChameleon", "shoes"),
            ("ClothingHeadsetChameleon", "ears"),
            ("ChameleonPDA", "id"),
            ("ClothingHandsChameleon", "gloves"),
        })
        {
            var item = storage.ContainedEntities.Single(uid => MetaData(uid).EntityPrototype?.ID == prototype);
            if (!_inventory.HasSlot(visit.Body, slot))
                continue;
            _containers.Remove(item, storage);
            if (!_inventory.TryEquip(visit.Body, item, slot, silent: true, force: true))
                _containers.Insert(item, storage);
        }
        if (_inventory.HasSlot(visit.Body, "back"))
            _inventory.TryEquip(visit.Body, backpack, "back", silent: true, force: true);
    }

    private void OnChameleonGridChanged(Entity<ApartmentChameleonGearComponent> item, ref GridUidChangedEvent args)
    {
        if (!AllowedChameleonGrid(item.Comp, args.NewGrid))
            _escapedChameleonGear.Add(item);
        // Grid changes propagate through every descendant, including closed containers
        // and carried bodies. Do not mutate the transform tree inside this event.
    }

    private void RemoveEscapedChameleonGear()
    {
        var escaped = _escapedChameleonGear.ToArray();
        _escapedChameleonGear.Clear();
        foreach (var item in escaped)
            if (TryComp<ApartmentChameleonGearComponent>(item, out var gear) && !AllowedChameleonGrid(gear, Transform(item).GridUid))
            {
                var equipment = ResidentialDeposits().FirstOrDefault(deposit => deposit.TemporaryGear.Contains(item));
                if (equipment != null && !ReadyForGearCleanup(equipment))
                { _escapedChameleonGear.Add(item); continue; }
                DeleteChameleonGear(item);
            }
    }

    private bool AllowedChameleonGrid(ApartmentChameleonGearComponent gear, EntityUid? grid) =>
        gear.Stowed || grid == gear.Grid || gear.Residential && (HasComp<ApartmentHubComponent>(grid) || HasComp<ApartmentGridComponent>(grid));

    private void RemoveChameleonGear(GearDeposit visit)
    {
        // Include items dropped on the floor or handed to another visitor.
        foreach (var item in visit.TemporaryGear)
            DeleteChameleonGear(item);
        visit.TemporaryGear.Clear();
        visit.Home = null;
        visit.StowedKits.Clear();
        if (visit.KitEscrow is { ContainedEntities.Count: 0 } storage && Exists(storage.Owner)) Del(storage.Owner);
        visit.KitEscrow = null;
    }

    private void DeleteChameleonGear(EntityUid item)
    {
        if (!Exists(item) || !TryComp<ApartmentChameleonGearComponent>(item, out var gear))
            return;

        // Keep purchases and other non-kit items placed in the backpack/PDA.
        // Move them back inside the original apartment before deleting their container.
        foreach (var child in ApartmentEntities(item).ToArray())
        {
            if (!Exists(child) || HasComp<ApartmentChameleonGearComponent>(child) || !HasComp<ApartmentChameleonGearComponent>(Transform(child).ParentUid))
                continue;
            var destination = gear.ReturnCoordinates;
            if (!destination.IsValid(EntityManager))
                throw new InvalidOperationException("Cannot preserve temporary-container contents: return point unavailable.");
            if (_containers.TryGetContainingContainer(child, out var container))
            {
                if (!_containers.Remove(child, container, force: true, destination: destination))
                    throw new InvalidOperationException("Cannot preserve temporary-container contents; container retained.");
            }
            else
                _transform.SetCoordinates(child, destination);
        }
        Del(item);
    }
}
