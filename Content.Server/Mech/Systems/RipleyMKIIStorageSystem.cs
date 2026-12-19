using Content.Shared.Actions;
using Content.Shared.Charges.Systems;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server.Mech.Systems;

[RegisterComponent]
public sealed partial class RipleyMKIIStorageComponent : Component
{
    public EntityUid? OpenAction;
}

public sealed class RipleyMKIIStorageSystem : EntitySystem
{
    private static readonly EntProtoId OpenAction = "ActionRipleyMKIIStorage";

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedChargesSystem _charges = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<RipleyMKIIStorageComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<RipleyMKIIStorageComponent, EntRemovedFromContainerMessage>(OnPilotRemoved);
        SubscribeLocalEvent<RipleyMKIIStorageComponent, MechOpenCargoEvent>(OnOpen);
        SubscribeLocalEvent<RipleyMKIIStorageComponent, MechEngineeringRefillEvent>(OnRefill);
    }

    private void OnPilotInserted(EntityUid uid, RipleyMKIIStorageComponent comp, EntInsertedIntoContainerMessage args)
    {
        if (TryComp<MechComponent>(uid, out var mech) && args.Container == mech.PilotSlot)
            _actions.AddAction(args.Entity, ref comp.OpenAction, OpenAction, uid);
    }

    private void OnPilotRemoved(EntityUid uid, RipleyMKIIStorageComponent comp, EntRemovedFromContainerMessage args)
    {
        if (TryComp<MechComponent>(uid, out var mech) && args.Container == mech.PilotSlot)
            _ui.CloseUi(uid, StorageComponent.StorageUiKey.Key, args.Entity);
    }

    private void OnOpen(EntityUid uid, RipleyMKIIStorageComponent comp, MechOpenCargoEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer || !TryComp<StorageComponent>(uid, out var storage))
            return;

        args.Handled = true;
        if (_ui.IsUiOpen(uid, StorageComponent.StorageUiKey.Key, args.Performer))
            _ui.CloseUi(uid, StorageComponent.StorageUiKey.Key, args.Performer);
        else
            _storage.OpenStorageUI(uid, args.Performer, storage);
    }

    private void OnRefill(EntityUid uid, RipleyMKIIStorageComponent comp, ref MechEngineeringRefillEvent args)
    {
        if (!args.Refilled)
            args.Refilled = TryRefillTool(uid, args.Tool);
    }

    public bool TryRefillTool(EntityUid uid, EntityUid tool)
    {
        if (!HasComp<RipleyMKIIStorageComponent>(uid) ||
            !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            !mech.EquipmentContainer.Contains(tool) ||
            !TryComp<StorageComponent>(uid, out var storage) || _charges.GetMissingCharges(tool) <= 0)
            return false;

        foreach (var cartridge in storage.Container.ContainedEntities)
        {
            if (_charges.TryTransferAmmo(tool, cartridge))
                return true;
        }

        return false;
    }
}
