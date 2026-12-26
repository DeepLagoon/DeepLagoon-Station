using Content.Server._DeepLagoon.ShuttleParking;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared._NF.Item;
using Content.Shared.GameTicking;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Stacks;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Containers;

namespace Content.Server._DeepLagoon.Reconstruction;

/// <summary>Private loading maps must never generate a second, fictitious inventory.</summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class ItemStagingComponent : Component;

/// <summary>
/// A container change has no initiator in the engine. Keep the confirmed relation separate
/// from the action that caused it. Carrying a filled bag changes exactly one relation.
/// </summary>
public sealed partial class ItemHistorySystem : EntitySystem
{
    [Dependency] private SharedReconstructionSystem _trace = default!;
    [Dependency] private SharedContainerSystem _containers = default!;

    private EntityQuery<ItemStagingComponent> _staging;
    private EntityQuery<ParkingStagingSnapshotComponent> _parking;
    private EntityQuery<StackComponent> _stacks;
    private EntityQuery<GunComponent> _guns;
    private EntityQuery<BallisticAmmoProviderComponent> _ballistics;
    private EntityQuery<RevolverAmmoProviderComponent> _revolvers;

    public bool Enabled => _trace.Enabled;

    public override void Initialize()
    {
        base.Initialize();
        _staging = GetEntityQuery<ItemStagingComponent>();
        _parking = GetEntityQuery<ParkingStagingSnapshotComponent>();
        _stacks = GetEntityQuery<StackComponent>();
        _guns = GetEntityQuery<GunComponent>();
        _ballistics = GetEntityQuery<BallisticAmmoProviderComponent>();
        _revolvers = GetEntityQuery<RevolverAmmoProviderComponent>();
        SubscribeLocalEvent<EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<EntRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<ItemComponent, PickedUpEvent>(OnPickedUp);
        SubscribeLocalEvent<ItemComponent, DroppedEvent>(OnDropped);
        SubscribeLocalEvent<ThrownEvent>(OnThrown);
        SubscribeLocalEvent<ThrowHitByEvent>(OnThrowHit);
        SubscribeLocalEvent<ItemComponent, StopThrowEvent>(OnThrowStopped);
        SubscribeLocalEvent<PullableComponent, PullStartedMessage>(OnPullStarted);
        SubscribeLocalEvent<PullableComponent, PullStoppedMessage>(OnPullStopped);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => ClearStorage());
    }

    public bool IsStaging(EntityUid uid) => TryComp(uid, out TransformComponent? xform) && IsStaging(xform);

    internal bool IsStaging(TransformComponent xform) =>
        xform.MapUid is { } map && (_staging.HasComp(map) || _parking.HasComp(map)) ||
        xform.GridUid is { } grid && _parking.HasComp(grid);

    private bool Tracked(EntityUid uid) => HasComp<ItemComponent>(uid) ||
        HasComp<ContainerManagerComponent>(uid) || HasComp<AmmoComponent>(uid) ||
        HasComp<CartridgeAmmoComponent>(uid);

    // Called synchronously after the observation's staging check, before any ECS mutation.
    internal void CaptureState(EntityUid uid, TransformComponent xform, MetaDataComponent meta)
    {
        if (!Enabled || TerminatingOrDeleted(uid, meta)) return;
        if (_containers.TryGetContainingContainer((uid, xform, meta), out var container))
            _trace.Record(TraceKind.Insert, subject: uid, target: container.Owner, detail: container.ID);
        if (_stacks.TryComp(uid, out var stack))
            _trace.Record(TraceKind.Stack, subject: uid, count: stack.Count);
        if (_guns.HasComp(uid) || _ballistics.HasComp(uid) || _revolvers.HasComp(uid))
            CaptureAmmo(uid);
    }

    public void CaptureAmmo(EntityUid uid)
    {
        if (!Enabled || TerminatingOrDeleted(uid) || IsStaging(uid))
            return;
        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(uid, ref ammo);
        _trace.Record(TraceKind.Ammo, subject: uid, count: ammo.Count, value: ammo.Capacity);
    }

    private void OnInserted(EntInsertedIntoContainerMessage ev)
    {
        if (!Enabled || !Tracked(ev.Entity) || IsStaging(ev.Container.Owner))
            return;
        _trace.Record(TraceKind.Insert, subject: ev.Entity, target: ev.Container.Owner,
            detail: ev.Container.ID);
    }

    private void OnRemoved(EntRemovedFromContainerMessage ev)
    {
        if (!Enabled || !Tracked(ev.Entity) || IsStaging(ev.Container.Owner))
            return;
        _trace.Record(TraceKind.Remove, subject: ev.Entity, target: ev.Container.Owner,
            detail: ev.Container.ID);
    }

    private void OnPickedUp(EntityUid uid, ItemComponent item, PickedUpEvent ev)
    {
        if (Enabled && !IsStaging(uid))
            _trace.Record(TraceKind.Pickup, ev.User, uid);
    }

    private void OnDropped(EntityUid uid, ItemComponent item, DroppedEvent ev)
    {
        if (Enabled && !IsStaging(uid))
            _trace.Record(TraceKind.Drop, ev.User, uid);
    }

    private void OnThrown(ref ThrownEvent ev)
    {
        if (Enabled && ev.User != null)
            _trace.Record(TraceKind.Action, ev.User, ev.Thrown, detail: "бросок");
    }

    private void OnThrowHit(ThrowHitByEvent ev)
    {
        if (Enabled && ev.User != null)
            _trace.Record(TraceKind.Action, ev.User, ev.Thrown, ev.Target, detail: "попадание при броске");
    }

    private void OnThrowStopped(EntityUid uid, ItemComponent item, StopThrowEvent ev)
    {
        if (Enabled && ev.User != null)
            _trace.Record(TraceKind.Action, ev.User, uid, detail: "конец броска");
    }

    // Both endpoints receive PullMessage, including when both are pullable.
    private void OnPullStarted(EntityUid uid, PullableComponent component, PullStartedMessage ev)
    {
        if (Enabled && ev.PulledUid == uid)
            _trace.Record(TraceKind.Action, ev.PullerUid, uid, detail: "начало перетаскивания");
    }

    private void OnPullStopped(EntityUid uid, PullableComponent component, PullStoppedMessage ev)
    {
        if (Enabled && ev.PulledUid == uid)
            _trace.Record(TraceKind.Action, ev.PullerUid, uid, detail: "конец перетаскивания");
    }
}
