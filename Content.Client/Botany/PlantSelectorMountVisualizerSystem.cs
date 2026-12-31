using Content.Shared.Botany.Components;
using Content.Shared.Item;
using Robust.Client.GameObjects;
using Robust.Shared.Containers;

namespace Content.Client.Botany;

/// <summary>Render the removable module from the client's resolved socket. The real server
/// container and purchase/session authority are unchanged. During prediction or state arrival
/// a separately replicated Installed flag may precede the hand/container transfer; the same
/// physical selector must never be shown in both its old hand and the mounted layers.</summary>
public sealed partial class PlantSelectorMountVisualizerSystem : EntitySystem
{
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedItemSystem _items = default!;
    [Dependency] private SpriteSystem _sprites = default!;

    public const string BodyLayer = "selector-mounted";
    public const string GlowLayer = "selector-mounted-glow";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantAnalyzerComponent, AppearanceChangeEvent>(OnAppearanceChanged);
        SubscribeLocalEvent<PlantAnalyzerComponent, EntInsertedIntoContainerMessage>(OnSocketChanged);
        SubscribeLocalEvent<PlantAnalyzerComponent, EntRemovedFromContainerMessage>(OnSocketChanged);
        UpdatesAfter.Add(typeof(ContainerSystem));
        UpdatesBefore.Add(typeof(SpriteSystem));
    }

    private void OnAppearanceChanged(EntityUid uid, PlantAnalyzerComponent component, ref AppearanceChangeEvent args)
    {
        Refresh(uid);
    }

    private void OnSocketChanged(EntityUid uid, PlantAnalyzerComponent component, ContainerModifiedMessage args)
    {
        if (args.Container.ID == PlantSelectorModuleComponent.SlotId)
            Refresh(uid); // Native predicted insert/eject: update in the same event.
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        // Reconcile after native client container state/PVS updates. Detached expected
        // contents can change without a local insertion event. No time-based delay,
        // allocation or repeated sprite/HUD invalidation when the visual stays unchanged.
        var query = EntityQueryEnumerator<PlantAnalyzerComponent, SpriteComponent, ItemComponent>();
        while (query.MoveNext(out var uid, out _, out var sprite, out var item))
            Refresh(uid, sprite, item);
    }

    private void Refresh(EntityUid uid)
    {
        if (TryComp<SpriteComponent>(uid, out var sprite) && TryComp<ItemComponent>(uid, out var item))
            Refresh(uid, sprite, item);
    }

    private void Refresh(EntityUid uid, SpriteComponent sprite, ItemComponent item)
    {
        if (TerminatingOrDeleted(uid))
            return;
        var mounted = LocalMounted(uid);
        var changed = SetLayer(uid, sprite, BodyLayer, mounted);
        changed |= SetLayer(uid, sprite, GlowLayer, mounted);
        var prefix = mounted ? "mounted" : null;
        if (item.HeldPrefix != prefix)
            _items.SetHeldPrefix(uid, prefix, component: item); // Native held visual and HUD notification.
        else if (changed)
            _items.VisualsChanged(uid); // Network may have delivered the prefix before the socket.
    }

    private bool SetLayer(EntityUid uid, SpriteComponent sprite, string key, bool visible)
    {
        // Never reserve a new layer: the approved 4-layer prototype contains the two
        // exact mount overlays. This is safe across repeated insert/eject and state replay.
        if (!_sprites.TryGetLayer((uid, sprite), key, out var layer, logMissing: false) || layer.Visible == visible)
            return false;
        _sprites.LayerSetVisible(layer, visible);
        return true;
    }

    private bool LocalMounted(EntityUid uid)
    {
        if (!_containers.TryGetContainer(uid, PlantSelectorModuleComponent.SlotId, out var container) ||
            container is not ContainerSlot socket)
        {
            // Initial remote PVS entry before the socket component is available.
            return _appearance.TryGetData<bool>(uid, PlantSelectorMountVisuals.Installed, out var installed) && installed;
        }

        if (socket.ContainedEntity is { } module)
        {
            // Rule out a temporarily stale container entry while the same entity is
            // still parented to an old hand. Native Insert removes old membership first.
            return HasComp<PlantSelectorModuleComponent>(module) &&
                   _containers.TryGetContainingContainer((module, null, null), out var actual) && actual == socket;
        }

        // A remote contained module may be PVS-detached and have no local entity.
        // The socket's native expected contents still represent an installed module.
        foreach (var expected in socket.PvsDetachedEntities)
        {
            if (TryGetEntity(expected, out var detached) &&
                _containers.TryGetContainingContainer((detached.Value, null, null), out var actual) && actual != socket)
                continue; // An available entity actually in another socket/hand is not mounted here.
            return true;
        }
        return false;
    }
}
