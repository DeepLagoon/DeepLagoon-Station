using System.Diagnostics;
using Content.Server.Salvage.Expeditions;
using Content.Shared.Mind.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Performance;

/// <summary>
/// Retires unloaded maps/grids a branch at a time, using normal entity deletion for each branch.
/// Containers and mobs remain atomic subtrees; no entity/component teardown runs on a worker.
/// </summary>
public sealed partial class StagedMapDeletionSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;
    private sealed class Removal(EntityUid root)
    {
        public readonly EntityUid Root = root;
        public readonly Stack<EntityUid> Parents = new([root]);
        public long Branches;
        public double MaximumMs;
        public readonly long Started = System.Diagnostics.Stopwatch.GetTimestamp();
        public bool UnclaimedExpedition;
        public bool DestinationWasEnabled;
        public TimeSpan RetryAt;
    }
    private readonly Queue<Removal> _pending = new();
    private readonly HashSet<EntityUid> _roots = new();
    private readonly HashSet<EntityUid> _checkedThisUpdate = new();
    private readonly HashSet<EntityUid> _priorityRoots = new();
    private bool _priorityChanged;
    private readonly HashSet<EntityUid> _deferredRoots = new();
    private readonly HashSet<EntityUid> _deferredThisUpdate = new();
    public int PendingCount => _pending.Count;
    public int DeferredCount => _deferredRoots.Count;
    public long CompletedCount { get; private set; }
    public long DeletedBranches { get; private set; }
    public bool IsPending(EntityUid root) => _roots.Contains(root);

    /// <summary>A live ship is waiting for this saved root to finish retiring.</summary>
    public void Prioritize(EntityUid root)
    {
        if (_roots.Contains(root) && _priorityRoots.Add(root)) _priorityChanged = true;
    }

    private void ApplyPriorities()
    {
        if (!_priorityChanged) return;
        _priorityChanged = false;
        var ordinary = new List<Removal>();
        var count = _pending.Count;
        for (var i = 0; i < count; i++)
        {
            var removal = _pending.Dequeue();
            if (_priorityRoots.Contains(removal.Root)) _pending.Enqueue(removal);
            else ordinary.Add(removal);
        }
        foreach (var removal in ordinary) _pending.Enqueue(removal);
    }

    /// <summary>
    /// Deletes one cancelled load branch, including a root linked by the loader
    /// before its transform has been initialized.
    /// </summary>
    public void DeleteBranch(EntityUid entity)
    {
        if (!Exists(entity))
            return;

        // Incremental loading can yield after MergeMaps has linked an allocated
        // grid to its staging map, before Startup initializes its transform.
        // Ordinary deletion expects such a transform not to be in its parent's
        // child set. Use the supported pre-initialization transform setter to
        // remove that link first, without starting components or spawning stock.
        if (TryComp<TransformComponent>(entity, out var transform) &&
            !transform.Initialized &&
            TryComp<TransformComponent>(transform.ParentUid, out var parent))
        {
            _transform.SetCoordinates(entity, transform,
                new EntityCoordinates(EntityUid.Invalid, transform.LocalPosition), oldParent: parent);
        }

        Del(entity);
    }

    /// <summary>
    /// Whether spawning at valid coordinates would put an entity on a retiring map or grid.
    /// Map-relative coordinates also need a spatial check: spawning can attach to a grid at that point.
    /// </summary>
    public bool IsPendingAt(EntityCoordinates coordinates)
    {
        if (_roots.Count == 0)
            return false;

        if (HasPendingAncestor(coordinates.EntityId)
            || (_transform.GetMap(coordinates) is { } map && IsPending(map))
            || (_transform.GetGrid(coordinates) is { } grid && IsPending(grid)))
            return true;

        return _maps.TryFindGridAt(_transform.ToMapCoordinates(coordinates), out var spatialGrid, out _)
            && IsPending(spatialGrid);
    }

    public void Queue(EntityUid root)
    {
        if (!Exists(root) || EntityManager.IsQueuedForDeletion(root) || HasPendingAncestor(root) || !_roots.Add(root)) return;
        var unclaimed = TryComp<SalvageExpeditionComponent>(root, out var expedition) && expedition.DispatchExpiresAt != null;
        var removal = new Removal(root)
        {
            UnclaimedExpedition = unclaimed,
        };
        // Paused maps remain addressable by FTL. Explicitly withdraw the destination
        // before any asynchronous teardown can start.
        if (TryComp<FTLDestinationComponent>(root, out var destination))
        {
            removal.DestinationWasEnabled = destination.Enabled;
            destination.Enabled = false;
            Dirty(root, destination);
        }
        if (TryComp<MapComponent>(root, out var map)) _maps.SetPaused(map.MapId, true);
        _pending.Enqueue(removal);
        if (expedition != null)
            Log.Info($"Queued expedition retirement: root={root} stage={expedition.Stage} unclaimed={removal.UnclaimedExpedition} pending={_pending.Count}");
    }

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0) return;
        ApplyPriorities();
        _checkedThisUpdate.Clear();
        _deferredThisUpdate.Clear();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var steps = 0;
        var adaptive = EntityManager.System<AdaptiveLoadSystem>();
        using var slice = adaptive.BackgroundWork.Acquire(AdaptiveWorkKind.MapDeletion, .004 * adaptive.BackgroundFactor);
        if (!slice.Granted) return;
        var budget = 4 * adaptive.BackgroundFactor;
        if (adaptive.Enabled && double.IsFinite(adaptive.TickWorkMs) && adaptive.TickWorkMs > 0)
        {
            // Share the remaining tick headroom instead of spending the full cleanup
            // allowance on top of a tick that is already at its limit. Keep a small
            // floor so retired maps cannot remain forever during a busy round.
            budget = Math.Min(budget, Math.Max(.25, 1000.0 / 30 - adaptive.TickWorkMs - 2));
        }
        // A granted progress slice may expire during setup or a scheduler/GC
        // pause. Always perform one bounded step; otherwise even the adaptive
        // starvation allowance can repeatedly finish without retiring anything.
        while (_pending.TryPeek(out var removal) && steps < 128 &&
               (steps == 0 || System.Diagnostics.Stopwatch.GetTimestamp() < slice.Deadline &&
                   System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds < budget))
        {
            steps++;
            // Rotating a protected head must not starve ordinary roots behind it,
            // or repeatedly rebuild protection for the same head in this tick.
            if (!_deferredThisUpdate.Add(removal.Root)) break;
            if (removal.RetryAt > _timing.CurTime)
            {
                _pending.Enqueue(_pending.Dequeue());
                continue;
            }
            _deferredThisUpdate.Remove(removal.Root);
            // A dispatch can be claimed after its expiry was queued, or a previously
            // accepted flight can still be inbound. The old deletion intent is stale.
            if (_checkedThisUpdate.Add(removal.Root) && CancelClaimedDispatchRetirement(removal))
                continue;
            if (TerminatingOrDeleted(removal.Root))
            {
                _pending.Dequeue(); _roots.Remove(removal.Root); _priorityRoots.Remove(removal.Root);
                _deferredRoots.Remove(removal.Root); CompletedCount++;
                if (removal.Branches > 128 || removal.MaximumMs >= 10)
                    Log.Info($"Staged map deletion complete: root={removal.Root} branches={removal.Branches} max_branch_ms={removal.MaximumMs:F2} wall_ms={System.Diagnostics.Stopwatch.GetElapsedTime(removal.Started).TotalMilliseconds:F1}");
                continue;
            }
            try
            {
                RefreshRetirementProtection(removal.Root);
            }
            catch (Exception ex)
            {
                Defer(removal, "protection_failed: " + ex.Message);
                continue;
            }
            if (_retirementProtection.Contains(removal.Root))
            {
                Defer(removal, "player_ship_or_inbound_flight");
                continue;
            }
            _deferredRoots.Remove(removal.Root);
            // An empty stack is not proof of completion if a callback left the
            // root alive. Only actual entity termination completes the request.
            if (removal.Parents.Count == 0) removal.Parents.Push(removal.Root);
            var parent = removal.Parents.Peek();
            if (!IsRetirementDescendant(parent, removal.Root)) { removal.Parents.Pop(); continue; }
            if (!TryComp<TransformComponent>(parent, out var transform)) { removal.Parents.Pop(); continue; }
            var children = transform.ChildEnumerator;
            EntityUid child;
            // Cancelled loads can also retire individual entities. Preserve
            // normal atomic mob/container teardown instead of peeling their
            // internal organs, actions or inventory off as independent roots.
            if (!HasComp<MapComponent>(parent) && !HasComp<MapGridComponent>(parent)) child = parent;
            else if (children.MoveNext(out child))
            {
                if (HasComp<MapGridComponent>(child)) { removal.Parents.Push(child); continue; }
            }
            else child = parent;

            if (_retirementProtection.Contains(parent) || _retirementProtection.Contains(child))
            {
                Defer(removal, "protected_branch_or_linked_grid");
                continue;
            }

            var finalizingGrid = child == parent && (HasComp<MapGridComponent>(child) || HasComp<MapComponent>(child));
            var before = System.Diagnostics.Stopwatch.GetTimestamp();
            DeleteBranch(child);
            if (child == parent && removal.Parents.Count > 0 && removal.Parents.Peek() == parent)
                removal.Parents.Pop();
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(before).TotalMilliseconds;
            removal.MaximumMs = Math.Max(removal.MaximumMs, elapsed);
            removal.Branches++;
            DeletedBranches++;
            if (elapsed >= 33.33) Log.Warning($"Slow map deletion branch: root={removal.Root} entity={child} elapsed_ms={elapsed:F2}");
            // Grid shutdown may itself be atomic. Never combine several grid/map
            // finalizations in a single frame, even when the first one was cheap.
            if (finalizingGrid) break;
        }
    }

    private bool CancelClaimedDispatchRetirement(Removal removal)
    {
        if (!removal.UnclaimedExpedition || removal.Branches != 0 || !TryComp<SalvageExpeditionComponent>(removal.Root, out var expedition))
            return false;

        var claimed = expedition.DispatchExpiresAt == null;
        var bodies = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (!claimed && bodies.MoveNext(out var body, out var mind, out var transform))
            claimed = mind.HasMind && !HasComp<Content.Shared.Ghost.GhostComponent>(body) && transform.MapUid == removal.Root;

        var inbound = false;
        var flights = AllEntityQuery<FTLComponent>();
        while (!claimed && !inbound && flights.MoveNext(out var flight))
            inbound = flight.State is (FTLState.Starting or FTLState.Travelling or FTLState.Arriving) &&
                !TerminatingOrDeleted(flight.TargetCoordinates.EntityId) &&
                _transform.GetMap(flight.TargetCoordinates) == removal.Root;
        if (!claimed && !inbound) return false;

        expedition.DispatchExpiresAt = claimed ? null : _timing.CurTime + TimeSpan.FromMinutes(5);
        Dirty(removal.Root, expedition);
        _pending.Dequeue();
        _roots.Remove(removal.Root);
        _priorityRoots.Remove(removal.Root);
        _deferredRoots.Remove(removal.Root);
        if (claimed && TryComp<MapComponent>(removal.Root, out var map))
            _maps.SetPaused(map.MapId, false);
        if (claimed && removal.DestinationWasEnabled && TryComp<FTLDestinationComponent>(removal.Root, out var destination))
        {
            destination.Enabled = true;
            Dirty(removal.Root, destination);
        }
        Log.Warning($"Cancelled stale unclaimed expedition retirement: root={removal.Root} claimed={claimed} inbound={inbound} removed_branches={removal.Branches}");
        return true;
    }

    public override void Shutdown()
    {
        // Shutdown has no tick budget; normal recursive deletion completes any outstanding requests.
        foreach (var removal in _pending) DeleteBranch(removal.Root);
        _pending.Clear(); _roots.Clear(); _priorityRoots.Clear(); _deferredRoots.Clear(); _priorityChanged = false;
        base.Shutdown();
    }
}
