using Content.Shared.Containers.ItemSlots;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server.Mech.Systems;

[RegisterComponent]
public sealed partial class MechClarkeOreComponent : Component
{
    [DataField] public float RegularRange = 2f;
    public EntityUid? MagnetAction;
    public EntityUid? OpenAction;
    public bool MagnetEnabled;
}

public sealed partial class MechSystem
{
    private static readonly EntProtoId ClarkeOreMagnetAction = "ActionClarkeOreMagnet";
    private static readonly EntProtoId ClarkeOreOpenAction = "ActionClarkeOreStorage";
    [Dependency] private ItemSlotsSystem _clarkeOreSlots = default!;

    private void InitializeClarkeOre()
    {
        SubscribeLocalEvent<MechClarkeOreComponent, EntInsertedIntoContainerMessage>(OnClarkeOreInserted);
        SubscribeLocalEvent<MechClarkeOreComponent, EntRemovedFromContainerMessage>(OnClarkeOreRemoved);
        SubscribeLocalEvent<MechClarkeOreComponent, ContainerIsInsertingAttemptEvent>(OnClarkeOreInsertAttempt);
        SubscribeLocalEvent<MechClarkeOreComponent, MechToggleCargoMagnetEvent>(OnClarkeOreToggle);
        SubscribeLocalEvent<MechClarkeOreComponent, MechOpenCargoEvent>(OnClarkeOreOpen);
        SubscribeLocalEvent<MagnetPickupComponent, StorageItemClickedEvent>(OnClarkeOreClicked);
        SubscribeLocalEvent<MechClarkeOreComponent, ClarkeOreMagnetQueryEvent>(OnClarkeOreMagnetQuery);
    }

    private EntityUid? GetClarkeOreBag(EntityUid uid)
    {
        return _clarkeOreSlots.TryGetSlot(uid, ClarkeOreMagnet.SlotId, out var slot) ? slot.Item : null;
    }

    private string? GetClarkeOrePrototype(EntityUid bag)
    {
        return TryComp<MetaDataComponent>(bag, out var meta) ? meta.EntityPrototype?.ID : null;
    }

    private void OnClarkeOreInsertAttempt(EntityUid uid, MechClarkeOreComponent ore, ContainerIsInsertingAttemptEvent args)
    {
        if (args.Container.ID != ClarkeOreMagnet.SlotId)
            return;

        if (!TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            GetClarkeOrePrototype(args.EntityUid) is not ("OreBag" or "OreBagOfHolding") ||
            !HasComp<StorageComponent>(args.EntityUid) || !HasComp<MagnetPickupComponent>(args.EntityUid))
            args.Cancel();
    }

    private void OnClarkeOreInserted(EntityUid uid, MechClarkeOreComponent ore, EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID == ClarkeOreMagnet.SlotId)
        {
            SetClarkeOreMagnet(ore, false);
            return;
        }

        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _cargoActions.AddAction(args.Entity, ref ore.MagnetAction, ClarkeOreMagnetAction, uid);
        _cargoActions.AddAction(args.Entity, ref ore.OpenAction, ClarkeOreOpenAction, uid);
        _cargoActions.SetToggled(ore.MagnetAction, ore.MagnetEnabled);
    }

    private void OnClarkeOreRemoved(EntityUid uid, MechClarkeOreComponent ore, EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == ClarkeOreMagnet.SlotId)
        {
            SetClarkeOreMagnet(ore, false);
            if (!TerminatingOrDeleted(args.Entity))
                _ui.CloseUi(args.Entity, StorageComponent.StorageUiKey.Key);
            return;
        }

        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        SetClarkeOreMagnet(ore, false);
        if (GetClarkeOreBag(uid) is { } bag)
            _ui.CloseUi(bag, StorageComponent.StorageUiKey.Key, args.Entity);
    }

    private void SetClarkeOreMagnet(MechClarkeOreComponent ore, bool enabled)
    {
        ore.MagnetEnabled = enabled;
        _cargoActions.SetToggled(ore.MagnetAction, enabled);
    }

    private void OnClarkeOreToggle(EntityUid uid, MechClarkeOreComponent ore, MechToggleCargoMagnetEvent args)
    {
        if (args.Handled || !IsCargoPilot(uid, args.Performer))
            return;

        args.Handled = true;
        if (GetClarkeOreBag(uid) == null)
        {
            _popup.PopupEntity(Loc.GetString("clarke-ore-bag-missing"), uid, args.Performer);
            return;
        }

        SetClarkeOreMagnet(ore, !ore.MagnetEnabled);
    }

    private void OnClarkeOreOpen(EntityUid uid, MechClarkeOreComponent ore, MechOpenCargoEvent args)
    {
        if (args.Handled || !IsCargoPilot(uid, args.Performer))
            return;

        args.Handled = true;
        if (GetClarkeOreBag(uid) is not { } bag || !TryComp<StorageComponent>(bag, out var storage))
        {
            _popup.PopupEntity(Loc.GetString("clarke-ore-bag-missing"), uid, args.Performer);
            return;
        }

        if (_ui.IsUiOpen(bag, StorageComponent.StorageUiKey.Key, args.Performer))
            _ui.CloseUi(bag, StorageComponent.StorageUiKey.Key, args.Performer);
        else
            _cargoStorage.OpenStorageUI(bag, args.Performer, storage);
    }

    private void OnClarkeOreClicked(EntityUid bag, MagnetPickupComponent magnet, ref StorageItemClickedEvent args)
    {
        if (args.Handled || !TryComp<MechPilotComponent>(args.User, out var pilot) ||
            !HasComp<MechClarkeOreComponent>(pilot.Mech) || !IsCargoPilot(pilot.Mech, args.User) ||
            GetClarkeOreBag(pilot.Mech) != bag || !TryComp<StorageComponent>(bag, out var storage) ||
            !storage.Container.Contains(args.Item))
            return;

        // Both hands hold the controls, so unload at the chassis like the cargo bay.
        args.Handled = true;
        _container.Remove(args.Item, storage.Container, destination: _impactTransform.GetMoverCoordinates(pilot.Mech));
    }

    private void OnClarkeOreMagnetQuery(EntityUid uid, MechClarkeOreComponent ore, ref ClarkeOreMagnetQueryEvent args)
    {
        if (!ore.MagnetEnabled || GetClarkeOreBag(uid) != args.Bag || !TryComp<MechComponent>(uid, out var mech) ||
            mech.Broken || mech.PilotSlot.ContainedEntity == null || mech.Energy <= 0 ||
            mech.IsPowerDisabled(_mechTiming.CurTime))
            return;

        args.Range = GetClarkeOrePrototype(args.Bag) switch
        {
            "OreBag" => ore.RegularRange,
            "OreBagOfHolding" when TryComp<MagnetPickupComponent>(args.Bag, out var magnet) => magnet.Range,
            _ => 0f,
        };
    }

    private void EjectBrokenClarkeOre(EntityUid uid)
    {
        if (!HasComp<MechClarkeOreComponent>(uid) ||
            !_clarkeOreSlots.TryGetSlot(uid, ClarkeOreMagnet.SlotId, out var slot) ||
            slot.ContainerSlot is not { } container || slot.Item is not { } bag)
            return;

        _container.Remove(bag, container, destination: _impactTransform.GetMoverCoordinates(uid));
    }
}
