using Content.Shared.Botany.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Item;
using Robust.Shared.Containers;

namespace Content.Server.Botany.Systems;

/// <summary>Projects the real socket contents into the world and in-hand sprites.</summary>
public sealed partial class PlantSelectorMountSystem : EntitySystem
{
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedItemSystem _items = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantAnalyzerComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PlantAnalyzerComponent, EntInsertedIntoContainerMessage>(OnContainerChanged);
        SubscribeLocalEvent<PlantAnalyzerComponent, EntRemovedFromContainerMessage>(OnContainerChanged);
    }

    private void OnMapInit(EntityUid uid, PlantAnalyzerComponent component, MapInitEvent args)
    {
        Refresh(uid);
    }

    private void OnContainerChanged(EntityUid uid, PlantAnalyzerComponent component, ContainerModifiedMessage args)
    {
        if (args.Container.ID != PlantSelectorModuleComponent.SlotId)
            return;

        Refresh(uid);
        // One system owns container subscriptions; notify the mounted selector BUI separately.
        if (args is EntRemovedFromContainerMessage)
            RaiseLocalEvent(uid, new PlantSelectorModuleRemovedEvent());
    }

    private void Refresh(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid) || !_slots.TryGetSlot(uid, PlantSelectorModuleComponent.SlotId, out var slot))
            return;

        var installed = slot.Item is { } module && HasComp<PlantSelectorModuleComponent>(module);
        _appearance.SetData(uid, PlantSelectorMountVisuals.Installed, installed);
        _items.SetHeldPrefix(uid, installed ? "mounted" : null);
    }
}

/// <summary>Raised after the analyzer module socket actually ejects or loses its contents.</summary>
public sealed class PlantSelectorModuleRemovedEvent : EntityEventArgs;
