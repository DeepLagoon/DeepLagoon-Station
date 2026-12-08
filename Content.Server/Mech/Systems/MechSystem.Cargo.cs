using System.Numerics;
using Content.Server.Mech.Components;
using Content.Shared.Actions;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Tag;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server.Mech.Systems;

public sealed partial class MechSystem
{
    private const float CargoScanInterval = 0.5f;
    private static readonly ProtoId<TagPrototype> DroneBlackBox = "DroneBlackBox";
    private static readonly EntProtoId CargoMagnetAction = "ActionMechToggleCargoMagnet";
    private static readonly EntProtoId OpenCargoAction = "ActionMechOpenCargo";

    [Dependency] private SharedActionsSystem _cargoActions = default!;
    [Dependency] private SharedStorageSystem _cargoStorage = default!;
    [Dependency] private EntityLookupSystem _cargoLookup = default!;
    [Dependency] private TagSystem _cargoTags = default!;

    private readonly HashSet<EntityUid> _nearbyCargo = new();
    private float _cargoElapsed;

    private void InitializeCargo()
    {
        SubscribeLocalEvent<MechCargoComponent, EntInsertedIntoContainerMessage>(OnCargoPilotInserted);
        SubscribeLocalEvent<MechCargoComponent, ContainerIsInsertingAttemptEvent>(OnCargoInsertAttempt);
        SubscribeLocalEvent<MechCargoComponent, MechToggleCargoMagnetEvent>(OnToggleCargoMagnet);
        SubscribeLocalEvent<MechCargoComponent, MechOpenCargoEvent>(OnOpenCargo);
        SubscribeLocalEvent<MechCargoComponent, StorageItemClickedEvent>(OnCargoItemClicked);
    }

    private void OnCargoPilotInserted(EntityUid uid, MechCargoComponent cargo, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _cargoActions.AddAction(args.Entity, ref cargo.ToggleAction, CargoMagnetAction, uid);
        _cargoActions.AddAction(args.Entity, ref cargo.OpenAction, OpenCargoAction, uid);
        _cargoActions.SetToggled(cargo.ToggleAction, cargo.MagnetEnabled);
    }

    private void OnCargoInsertAttempt(EntityUid uid, MechCargoComponent cargo, ContainerIsInsertingAttemptEvent args)
    {
        if (!args.AssumeEmpty && TryComp<StorageComponent>(uid, out var storage) && args.Container == storage.Container &&
            storage.Container.ContainedEntities.Count >= cargo.Capacity)
            args.Cancel();
    }

    private void OnToggleCargoMagnet(EntityUid uid, MechCargoComponent cargo, MechToggleCargoMagnetEvent args)
    {
        if (args.Handled || !IsCargoPilot(uid, args.Performer))
            return;

        args.Handled = true;
        SetCargoMagnet(cargo, !cargo.MagnetEnabled);
    }

    private void OnOpenCargo(EntityUid uid, MechCargoComponent cargo, MechOpenCargoEvent args)
    {
        if (args.Handled || !IsCargoPilot(uid, args.Performer) || !TryComp<StorageComponent>(uid, out var storage))
            return;

        args.Handled = true;
        if (_ui.IsUiOpen(uid, StorageComponent.StorageUiKey.Key, args.Performer))
            _ui.CloseUi(uid, StorageComponent.StorageUiKey.Key, args.Performer);
        else
            _cargoStorage.OpenStorageUI(uid, args.Performer, storage);
    }

    private void OnCargoItemClicked(EntityUid uid, MechCargoComponent cargo, ref StorageItemClickedEvent args)
    {
        if (args.Handled || !IsCargoPilot(uid, args.User) || !TryComp<StorageComponent>(uid, out var storage) ||
            !storage.Container.Contains(args.Item))
            return;

        args.Handled = true;
        if (!_container.Remove(args.Item, storage.Container, destination: _impactTransform.GetMoverCoordinates(uid)))
            return;

        // The ejected box is still within range. Leave it available for retrieval.
        if (cargo.MagnetEnabled)
        {
            SetCargoMagnet(cargo, false);
            _popup.PopupEntity(Loc.GetString("mech-cargo-magnet-paused"), uid, args.User);
        }
    }

    private bool IsCargoPilot(EntityUid uid, EntityUid user) =>
        TryComp<MechComponent>(uid, out var mech) && !mech.Broken && mech.PilotSlot.ContainedEntity == user;

    private void SetCargoMagnet(MechCargoComponent cargo, bool enabled)
    {
        cargo.MagnetEnabled = enabled;
        _cargoActions.SetToggled(cargo.ToggleAction, enabled);
    }

    private void EjectBrokenMechCargo(EntityUid uid)
    {
        if (!HasComp<MechCargoComponent>(uid) || !TryComp<StorageComponent>(uid, out var storage))
            return;

        _ui.CloseUi(uid, StorageComponent.StorageUiKey.Key);
        _container.EmptyContainer(storage.Container, destination: _impactTransform.GetMoverCoordinates(uid));
    }

    private void UpdateCargoMagnets(float frameTime)
    {
        _cargoElapsed += frameTime;
        if (_cargoElapsed < CargoScanInterval)
            return;

        _cargoElapsed %= CargoScanInterval;
        var query = EntityQueryEnumerator<MechCargoComponent, MechComponent, StorageComponent>();
        while (query.MoveNext(out var uid, out var cargo, out var mech, out var storage))
        {
            if (!cargo.MagnetEnabled || mech.Broken || mech.PilotSlot.ContainedEntity == null ||
                mech.BatterySlot.ContainedEntity == null || mech.Energy <= 0 ||
                mech.IsPowerDisabled(_mechTiming.CurTime) || storage.Container.ContainedEntities.Count >= cargo.Capacity)
                continue;

            _cargoLookup.GetEntitiesInRange(uid, cargo.Range, _nearbyCargo, LookupFlags.Dynamic | LookupFlags.Sundries);
            var origin = _impactTransform.GetMapCoordinates(uid);
            var radiusSquared = cargo.Range * cargo.Range;
            foreach (var box in _nearbyCargo)
            {
                if (storage.Container.ContainedEntities.Count >= cargo.Capacity)
                    break;

                if (!_cargoTags.HasTag(box, DroneBlackBox) || _container.IsEntityOrParentInContainer(box))
                    continue;

                var position = _impactTransform.GetMapCoordinates(box);
                if (origin.MapId != position.MapId || Vector2.DistanceSquared(origin.Position, position.Position) > radiusSquared)
                    continue;

                // Standard item storage keeps the original box and all of its data intact.
                _cargoStorage.Insert(uid, box, out _, storageComp: storage, playSound: false, stackAutomatically: false);
            }
            _nearbyCargo.Clear();
        }
    }
}
