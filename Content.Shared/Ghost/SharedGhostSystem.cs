using Content.Shared.Emoting;
using Content.Shared.Hands;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Popups;
using Robust.Shared.Serialization;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;
using System.Numerics;

namespace Content.Shared.Ghost
{
    /// <summary>
    /// System for the <see cref="GhostComponent"/>.
    /// Prevents ghosts from interacting when <see cref="GhostComponent.CanGhostInteract"/> is false.
    /// </summary>
    public abstract partial class SharedGhostSystem : EntitySystem
    {
        [Dependency] protected SharedPopupSystem Popup = default!;
        [Dependency] private SharedPhysicsSystem _physics = default!;
        [Dependency] private IGameTiming _timing = default!;

        public override void Initialize()
        {
            base.Initialize();
            SubscribeLocalEvent<GhostComponent, UseAttemptEvent>(OnAttempt);
            SubscribeLocalEvent<GhostComponent, InteractionAttemptEvent>(OnAttemptInteract);
            SubscribeLocalEvent<GhostComponent, EmoteAttemptEvent>(OnAttempt);
            SubscribeLocalEvent<GhostComponent, DropAttemptEvent>(OnAttempt);
            SubscribeLocalEvent<GhostComponent, PickupAttemptEvent>(OnAttempt);
            SubscribeLocalEvent<GhostComponent, EntParentChangedMessage>(OnParentChanged);
        }

        private void OnParentChanged(Entity<GhostComponent> ent, ref EntParentChangedMessage args)
        {
            // Grid traversal conserves physical momentum before raising this event. Observers are controlled
            // directly and must not inherit a shuttle's linear or tangential launch velocity.
            if (_timing.ApplyingState || !TryComp<PhysicsComponent>(ent, out var body))
                return;

            _physics.SetLinearVelocity(ent, Vector2.Zero, body: body);
            _physics.SetAngularVelocity(ent, 0f, body: body);
        }

        protected void SetAdminMovement(Entity<GhostComponent> ent, bool enabled)
        {
            if (ent.Comp.AdminMovement == enabled)
                return;

            ent.Comp.AdminMovement = enabled;
            Dirty(ent);
            ApplyAdminMovement(ent);
        }

        protected void ApplyAdminMovement(Entity<GhostComponent> ent)
        {
            if (!TryComp<PhysicsComponent>(ent, out var physics))
                return;

            ent.Comp.OriginalIgnorePaused ??= physics.IgnorePaused;
            var ignorePaused = ent.Comp.OriginalIgnorePaused.Value || ent.Comp.AdminMovement;
            if (physics.IgnorePaused == ignorePaused)
                return;

            physics.IgnorePaused = ignorePaused;
            var ev = new GhostMovementChangedEvent();
            RaiseLocalEvent(ent, ref ev);
        }

        private void OnAttemptInteract(Entity<GhostComponent> ent, ref InteractionAttemptEvent args)
        {
            if (!ent.Comp.CanGhostInteract)
                args.Cancelled = true;
        }

        private void OnAttempt(EntityUid uid, GhostComponent component, CancellableEntityEventArgs args)
        {
            if (!component.CanGhostInteract)
                args.Cancel();
        }

        public void SetTimeOfDeath(EntityUid uid, TimeSpan value, GhostComponent? component)
        {
            if (!Resolve(uid, ref component))
                return;

            component.TimeOfDeath = value;
        }

        public void SetCanReturnToBody(EntityUid uid, bool value, GhostComponent? component = null)
        {
            if (!Resolve(uid, ref component))
                return;

            component.CanReturnToBody = value;
        }

        public void SetCanReturnToBody(GhostComponent component, bool value)
        {
            component.CanReturnToBody = value;
        }
    }

    [ByRefEvent]
    public readonly record struct GhostMovementChangedEvent;

    /// <summary>
    /// A client to server request to get places a ghost can warp to.
    /// Response is sent via <see cref="GhostWarpsResponseEvent"/>
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class GhostWarpsRequestEvent : EntityEventArgs
    {
    }

    [Serializable, NetSerializable]
    public enum GhostWarpKind : byte
    {
        Alive,
        Critical,
        Dead,
        Ghost,
        AdminGhost,
        Point,
    }

    /// <summary>One destination, not one account. A body and its visiting ghost are distinct.</summary>
    [Serializable, NetSerializable]
    public readonly record struct GhostWarp(
        NetEntity Entity,
        string DisplayName,
        GhostWarpKind Kind,
        string? JobId = null,
        bool Disconnected = false)
    {
        public bool IsWarpPoint => Kind == GhostWarpKind.Point;
        public bool IsGhost => Kind is GhostWarpKind.Ghost or GhostWarpKind.AdminGhost;
    }

    /// <summary>
    /// A server to client response for a <see cref="GhostWarpsRequestEvent"/>.
    /// Contains players, and locations a ghost can warp to
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class GhostWarpsResponseEvent : EntityEventArgs
    {
        public GhostWarpsResponseEvent(List<GhostWarp> warps)
        {
            Warps = warps;
        }

        /// <summary>
        /// A list of warp points.
        /// </summary>
        public List<GhostWarp> Warps { get; }
    }

    /// <summary>
    ///  A client to server request for their ghost to be warped to an entity
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class GhostWarpToTargetRequestEvent : EntityEventArgs
    {
        public NetEntity Target { get; }

        public GhostWarpToTargetRequestEvent(NetEntity target)
        {
            Target = target;
        }
    }

    /// <summary>
    /// A client to server request for their ghost to be warped to the most followed entity.
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class GhostnadoRequestEvent : EntityEventArgs;

    /// <summary>
    /// A client to server request for their ghost to return to body
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class GhostReturnToBodyRequest : EntityEventArgs
    {
    }

    /// <summary>
    /// A server to client update with the available ghost role count
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class GhostUpdateGhostRoleCountEvent : EntityEventArgs
    {
        public int AvailableGhostRoles { get; }

        public GhostUpdateGhostRoleCountEvent(int availableGhostRoleCount)
        {
            AvailableGhostRoles = availableGhostRoleCount;
        }
    }
}
