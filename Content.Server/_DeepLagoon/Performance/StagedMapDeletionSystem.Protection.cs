using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Bank;
using Content.Server.StationEvents.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class StagedMapDeletionSystem
{
    // Scratch data for one decision. Never reuse a protection decision across
    // destructive callbacks. In particular a mind can change without moving.
    private readonly HashSet<EntityUid> _retirementProtection = new();
    private readonly List<(EntityUid Uid, LinkedLifecycleGridParentComponent Links)> _retirementLinks = new();

    // Index only the potential local sources in the current large tree. A new
    // component or an incoming subtree invalidates membership. External references
    // (minds, FTL) and mutable local mind slots are read live before every branch.
    private EntityUid _indexedRoot;
    private EntityUid _indexCandidate;
    internal long IndexBuilds { get; private set; }
    private readonly List<EntityUid> _localMindSlots = new();
    private readonly HashSet<EntityUid> _itemBranch = new();
    private readonly List<EntityUid> _itemWalk = new();
    public long ItemProtectionChecks { get; private set; }

    private void ClearRetirementIndex()
    {
        _indexedRoot = EntityUid.Invalid;
        _indexCandidate = EntityUid.Invalid;
        _localMindSlots.Clear();
        _retirementLinks.Clear();
        _retirementProtection.Clear();
        _itemBranch.Clear();
        _itemWalk.Clear();
    }

    private void OnProtectionAdded(AddedComponentEventArgs args)
    {
        if (_indexedRoot.IsValid() && args.BaseArgs.Component is ActorComponent or MindContainerComponent
            or BankCharacterComponent or RecoveryBodyComponent or ShipOwnershipComponent or LinkedLifecycleGridParentComponent
            or CargoProtectionComponent)
            _indexedRoot = EntityUid.Invalid;
    }

    private void OnProtectionMoved(ref EntParentChangedMessage args)
    {
        if (_roots.Count != 0 && args.Transform.GridUid is { } grid && grid != args.Entity &&
            _roots.TryGetValue(grid, out var pending) && pending.Value.AutomaticGrid &&
            !TerminatingOrDeleted(args.Entity) && !HasComp<Robust.Shared.Audio.Components.AudioComponent>(args.Entity))
            pending.Value.NewCargo = true;
        if (!_indexedRoot.IsValid() || !args.Transform.ParentUid.IsValid()) return;
        if (args.Entity == _indexedRoot || args.Transform.MapUid == _indexedRoot ||
            args.Transform.GridUid == _indexedRoot || IsRetirementDescendant(args.Transform.ParentUid, _indexedRoot, uncertain: true))
            _indexedRoot = EntityUid.Invalid;
    }

    internal long DirectSubtreeChecks { get; private set; }

    private static bool NeedsLiveSubtreeCheck(TransformComponent transform, bool grid) =>
        !transform.Initialized || !grid && transform.ChildCount > 0;

    private bool CheckNextBranchProtection(Removal removal)
    {
        // A container (or a pre-init branch) requires a full live check even
        // after building the index. Avoid building it just to discard it.
        // This peek only selects the check. Never carry the child or a verdict
        // through cargo callbacks or use the peek as authority to delete.
        if (_indexedRoot != removal.Root && !removal.AutomaticGrid &&
            removal.Parents.TryPeek(out var parent) && TryComp(parent, out TransformComponent? transform))
        {
            var children = transform.ChildEnumerator;
            if (children.MoveNext(out var child) && TryComp(child, out TransformComponent? current) &&
                NeedsLiveSubtreeCheck(current, HasComp<MapGridComponent>(child)))
            {
                DirectSubtreeChecks++;
                return IsRetirementProtected(removal.Root);
            }
        }

        return BranchProtected(removal.Root);
    }

    private bool BranchProtected(EntityUid root)
    {
        if (_indexedRoot != root)
        {
            // Small jobs interleaved by the scheduler need a complete live check,
            // but that check does not use or replace the large tree's membership.
            // Moves and component additions still invalidate it during callbacks.
            if (!TryComp(root, out TransformComponent? transform) || !transform.Initialized ||
                (!HasComp<MapComponent>(root) && !HasComp<MapGridComponent>(root)) ||
                !LargeRetirementTree(transform))
                return IsRetirementProtected(root);

            // The scheduler interleaves one branch from an overdue root with
            // the active map. Run the full protection check for a one-off visit.
            // Replace the index only if this root is actually getting more work.
            if (_indexedRoot.IsValid() && _indexCandidate != root)
            {
                _indexCandidate = root;
                return IsRetirementProtected(root);
            }

            _indexedRoot = EntityUid.Invalid;
            _localMindSlots.Clear();
            IndexBuilds++;
            if (!IndexSimpleTree(root))
                return IsRetirementProtected(root);
            _indexedRoot = root;
        }

        _indexCandidate = EntityUid.Invalid;
        IndexedChecks++;
        _retirementProtection.Clear();
        foreach (var uid in _localMindSlots)
            if (TryComp<MindContainerComponent>(uid, out var slot) && slot.HasMind && SourceInside(uid, root))
                return true;

        var minds = AllEntityQuery<MindComponent>();
        while (minds.MoveNext(out var mind))
        {
            if (Inside(mind.OwnedEntity) || Inside(mind.VisitingEntity) || Inside(mind.LastMob) ||
                mind.OriginalOwnedEntity is { } original && TryGetEntity(original, out var body) && Inside(body))
                return true;
        }

        var flights = AllEntityQuery<FTLComponent>();
        while (flights.MoveNext(out var uid, out var flight))
        {
            if (TerminatingOrDeleted(uid) || flight.State is not (FTLState.Starting or FTLState.Travelling or FTLState.Arriving)) continue;
            if (Inside(uid)) return true;
            var target = flight.TargetCoordinates;
            if (TerminatingOrDeleted(target.EntityId)) continue;
            if (Inside(target.EntityId) || _maps.TryFindGridAt(_transform.ToMapCoordinates(target), out var grid, out _) &&
                Inside(grid) && !WaitingForFrozenCopy(uid, flight, grid))
                return true;
        }
        return false;

        bool Inside(EntityUid? uid) => uid is { } entity && SourceInside(entity, root);
    }

    private bool WaitingForFrozenCopy(EntityUid ship, FTLComponent flight, EntityUid grid) =>
        flight.State == FTLState.Travelling && Transform(ship).MapUid is { } hyperspace &&
        HasComp<FTLMapComponent>(hyperspace) &&
        EntityManager.System<Content.Server._DeepLagoon.SpaceChunks.SpaceChunkSystem>()
            .IsFrozenCopyAt(grid, flight.TargetCoordinates);

    private bool LargeRetirementTree(TransformComponent transform)
    {
        if (transform.ChildCount >= 8) return true;
        // A private map often has exactly one child, the entire sold hull.
        var children = transform.ChildEnumerator;
        while (children.MoveNext(out var child))
            if (HasComp<MapGridComponent>(child) && TryComp<TransformComponent>(child, out var grid) &&
                grid.Initialized && grid.ChildCount >= 8) return true;
        return false;
    }

    private bool IndexSimpleTree(EntityUid root)
    {
        // A linked master may cascade outside this tree. Use the complete
        // transitive protection pass for it and for any non-trivial local guard.
        if (Contains<LinkedLifecycleGridParentComponent>() || Contains<CargoProtectionComponent>() || Contains<ActorComponent>() ||
            Contains<BankCharacterComponent>() || Contains<RecoveryBodyComponent>() ||
            Contains<ShipOwnershipComponent>(exceptRoot: true))
            return false;
        // Many empty slots share the same grid. Reuse a negative ancestry
        // result only for siblings within this read-only scan. No parent or
        // membership result from this shortcut survives a deletion callback.
        var outsideParent = EntityUid.Invalid;
        var slots = AllEntityQuery<MindContainerComponent>();
        while (slots.MoveNext(out var uid, out _))
        {
            if (TerminatingOrDeleted(uid))
                continue;
            if (!TryComp<TransformComponent>(uid, out var slot))
                throw new InvalidOperationException("Cannot verify retirement ancestry");
            if (uid != root)
            {
                if (slot.ParentUid == outsideParent)
                    continue;
                if (!SourceInside(slot.ParentUid, root, depth: 1))
                {
                    outsideParent = slot.ParentUid;
                    continue;
                }
            }

            _localMindSlots.Add(uid);
        }
        return true;

        bool Contains<T>(bool exceptRoot = false) where T : Component
        {
            var query = AllEntityQuery<T>();
            while (query.MoveNext(out var uid, out _))
                if ((!exceptRoot || uid != root) && SourceInside(uid, root)) return true;
            return false;
        }
    }

    private bool SourceInside(EntityUid uid, EntityUid root, int depth = 0)
    {
        for (; uid.IsValid() && !TerminatingOrDeleted(uid); depth++)
        {
            if (depth >= 512 || !TryComp<TransformComponent>(uid, out var transform))
                throw new InvalidOperationException("Cannot verify retirement ancestry");
            if (uid == root) return true;
            uid = transform.ParentUid;
        }
        return false;
    }

    private void ProtectRetirementAncestry(EntityUid? entity)
    {
        var depth = 0;
        while (entity is { } uid && uid.IsValid() && !TerminatingOrDeleted(uid))
        {
            if (++depth > 512) throw new InvalidOperationException("Protected transform ancestry exceeds 512 entities");
            if (!_retirementProtection.Add(uid)) return;
            if (!TryComp<TransformComponent>(uid, out var transform))
                throw new InvalidOperationException($"Protected entity {uid} has no transform");
            entity = transform.ParentUid;
        }
    }

    /// <summary>
    /// Items have small local trees. Inspect those trees directly instead of rebuilding
    /// every protected ancestor on every map for each item in a pile. The scratch sets
    /// hold no decisions across calls, even when two deletions run in the same tick.
    /// </summary>
    internal bool IsItemRetirementProtected(EntityUid root)
    {
        ItemProtectionChecks++;
        _itemBranch.Clear();
        _itemWalk.Clear();
        _itemWalk.Add(root);
        var complex = false;
        for (var i = 0; i < _itemWalk.Count; i++)
        {
            var uid = _itemWalk[i];
            if (!_itemBranch.Add(uid) || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                !TryComp(uid, out TransformComponent? x) || HasComp<CargoProtectionComponent>(uid) ||
                HasComp<ActorComponent>(uid) || HasComp<BankCharacterComponent>(uid) ||
                TryComp<MindContainerComponent>(uid, out var slot) && slot.HasMind ||
                TryComp<RecoveryBodyComponent>(uid, out var recovery) && recovery.User != Guid.Empty ||
                HasComp<ShipOwnershipComponent>(uid))
                return true;
            complex |= HasComp<LinkedLifecycleGridParentComponent>(uid) || HasComp<MapGridComponent>(uid) ||
                       HasComp<MapComponent>(uid);
            var children = x.ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                if (_itemWalk.Count >= 8192) return true;
                _itemWalk.Add(child);
            }
        }

        // Only a linked master can cause deletion outside the transform subtree.
        // Only a grid/map could be protected by a map-relative FTL landing point.
        if (complex) return IsRetirementProtected(root);

        // These references may be assigned directly, without moving or dirtying
        // a component. Read them live, including paused and remote entities.
        var minds = AllEntityQuery<MindComponent>();
        while (minds.MoveNext(out var mind))
        {
            if (Inside(mind.OwnedEntity) || Inside(mind.VisitingEntity) || Inside(mind.LastMob) ||
                mind.OriginalOwnedEntity is { } original && TryGetEntity(original, out var body) && Inside(body))
                return true;
        }

        var flights = AllEntityQuery<FTLComponent>();
        while (flights.MoveNext(out var ship, out var flight))
        {
            if (TerminatingOrDeleted(ship) || flight.State is not (FTLState.Starting or FTLState.Travelling or FTLState.Arriving))
                continue;
            if (_itemBranch.Contains(ship) || _itemBranch.Contains(flight.TargetCoordinates.EntityId))
                return true;
        }
        return false;

        bool Inside(EntityUid? uid) => uid is { } entity && _itemBranch.Contains(entity);
    }

    internal bool IsRetirementProtected(EntityUid root)
    {
        RefreshRetirementProtection(root);
        return _retirementProtection.Contains(root);
    }

    internal bool AnyRetirementProtected(HashSet<EntityUid> roots)
    {
        // Snapshot commits have no ownership exemption, even for the first root.
        RefreshRetirementProtection(EntityUid.Invalid);
        return _retirementProtection.Overlaps(roots);
    }

    // Admission only. Evaluate all candidates in one scan without exposing the
    // mutable index or exempting an owned ship. Deletion still rechecks live state.
    internal void ExcludeProtectedRetirementRoots(HashSet<EntityUid> candidates)
    {
        RefreshRetirementProtection(EntityUid.Invalid);
        candidates.RemoveWhere(_retirementProtection.Contains);
    }

    private void RefreshRetirementProtection(EntityUid root)
    {
        ProtectionScans++;
        _retirementProtection.Clear();
        // A pending shipment might have been placed into an unrelated bag or
        // vehicle. Neither a snapshot commit nor a linked deletion may take it.
        var cargo = AllEntityQuery<CargoProtectionComponent>();
        while (cargo.MoveNext(out var uid, out _)) ProtectRetirementAncestry(uid);
        var actors = AllEntityQuery<ActorComponent>();
        while (actors.MoveNext(out var uid, out _)) ProtectRetirementAncestry(uid);
        var containers = AllEntityQuery<MindContainerComponent>();
        while (containers.MoveNext(out var uid, out var container))
            if (container.HasMind) ProtectRetirementAncestry(uid);
        var minds = AllEntityQuery<MindComponent>();
        while (minds.MoveNext(out var mind))
        {
            ProtectRetirementAncestry(mind.OwnedEntity);
            ProtectRetirementAncestry(mind.VisitingEntity);
            ProtectRetirementAncestry(mind.LastMob);
            if (mind.OriginalOwnedEntity is { } original && TryGetEntity(original, out var originalBody))
                ProtectRetirementAncestry(originalBody);
        }
        var characters = AllEntityQuery<BankCharacterComponent>();
        while (characters.MoveNext(out var uid, out _)) ProtectRetirementAncestry(uid);
        var recovery = AllEntityQuery<RecoveryBodyComponent>();
        while (recovery.MoveNext(out var uid, out var body))
            if (body.User != Guid.Empty) ProtectRetirementAncestry(uid);

        var ships = AllEntityQuery<ShipOwnershipComponent>();
        while (ships.MoveNext(out var uid, out _))
        {
            // An explicitly retired empty ship may be a sold/parked original.
            // Ownership must still protect ships inside a retiring map, and
            // ships elsewhere reached through LinkedLifecycleGrid callbacks.
            if (uid != root) ProtectRetirementAncestry(uid);
        }
        var flights = AllEntityQuery<FTLComponent>();
        while (flights.MoveNext(out var uid, out var flight))
        {
            if (TerminatingOrDeleted(uid) || flight.State is not (FTLState.Starting or FTLState.Travelling or FTLState.Arriving)) continue;
            ProtectRetirementAncestry(uid);
            var target = flight.TargetCoordinates;
            if (TerminatingOrDeleted(target.EntityId)) continue;
            ProtectRetirementAncestry(target.EntityId);
            // Map-relative destinations can land on a queued grid at that point.
            if (_maps.TryFindGridAt(_transform.ToMapCoordinates(target), out var grid, out _) &&
                !WaitingForFrozenCopy(uid, flight, grid))
                ProtectRetirementAncestry(grid);
        }

        try
        {
            var links = AllEntityQuery<LinkedLifecycleGridParentComponent>();
            while (links.MoveNext(out var uid, out var component))
                if (!TerminatingOrDeleted(uid)) _retirementLinks.Add((uid, component));
            // Deleting a master can synchronously delete a grid outside its transform
            // subtree. Propagate protection backwards through the complete cascade,
            // including linked cycles and a master nested under another branch.
            bool changed;
            do
            {
                changed = false;
                foreach (var (uid, component) in _retirementLinks)
                {
                    if (_retirementProtection.Contains(uid)) continue;
                    foreach (var linked in component.LinkedEntities)
                    {
                        if (!_retirementProtection.Contains(linked)) continue;
                        ProtectRetirementAncestry(uid);
                        changed = true;
                        break;
                    }
                }
            } while (changed);
        }
        finally
        {
            // This scratch list contains component references. A one-off
            // preview may be the last protection scan for the whole round.
            _retirementLinks.Clear();
        }
    }

    private bool IsRetirementDescendant(EntityUid entity, EntityUid root, bool uncertain = false)
    {
        for (var depth = 0; entity.IsValid() && !TerminatingOrDeleted(entity); depth++)
        {
            if (entity == root) return true;
            if (depth >= 512 || !TryComp<TransformComponent>(entity, out var transform)) return uncertain;
            entity = transform.ParentUid;
        }
        return false;
    }

    private bool HasPendingAncestor(EntityUid entity)
    {
        for (var depth = 0; depth < 512 && !TerminatingOrDeleted(entity); depth++)
        {
            if (IsPending(entity)) return true;
            if (!TryComp<TransformComponent>(entity, out var transform) || !transform.ParentUid.IsValid()) return false;
            entity = transform.ParentUid;
        }
        return false;
    }

    private void Defer(Removal removal, string reason)
    {
        var node = _roots[removal.Root];
        RemoveReservation(removal);
        node.List!.Remove(node);
        removal.RetryAt = _timing.CurTime + TimeSpan.FromSeconds(1);
        if (removal.Priority)
            _priorityRetries.Enqueue(node, removal.RetryAt);
        else
            _waiting.AddLast(node);
        // Return a live surface to its crew. The incremental loader also runs MapInit
        // on private parking drafts, which must stay paused while protected.
        if (TryComp<MapComponent>(removal.Root, out var map) && map.MapInitialized)
            _maps.SetPaused((removal.Root, map), HasComp<ParkingStagingSnapshotComponent>(removal.Root));
        if (TryComp<FTLDestinationComponent>(removal.Root, out var destination) && destination.Enabled)
        {
            destination.Enabled = false;
            Dirty(removal.Root, destination);
        }
        var lane = _lanes[(int)removal.Kind];
        // Do not turn arbitrary exception messages and entity IDs into metric keys.
        var detail = reason.IndexOf(':');
        var category = detail < 0 ? reason : reason[..detail];
        removal.DeferredReason = category;
        lane.Block(category);
        if (_deferredRoots.Add(removal.Root))
        {
            lane.Deferred++;
            removal.Source.Deferred++;
            Log.Warning($"Deferred map retirement: root={removal.Root} reason={reason} removed_branches={removal.Branches} pending={PendingCount} deferred={DeferredCount}");
        }
    }
}
