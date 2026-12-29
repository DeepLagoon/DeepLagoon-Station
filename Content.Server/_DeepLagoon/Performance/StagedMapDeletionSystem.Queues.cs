using System.Linq;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Shared._Mono.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server._DeepLagoon.Performance;

/// <summary>
/// Counters are cumulative. Wait percentiles cover the last 256 first destructive
/// steps in this lane. BudgetMs is the portion of work inside the granted deadline.
/// A promotion leaves the source lane and counts as an admission in Arrival.
/// </summary>
public readonly record struct RetirementQueueSnapshot(
    RetirementClass Kind, int Pending, int Deferred, long Admitted, long Promoted, long Completed,
    long Cancelled, long DeletedEntities, long Branches, double OldestSeconds, double WaitP50Seconds,
    double WaitP95Seconds, double WorkMs, double BudgetMs, IReadOnlyDictionary<string, long> BlockReasons);

/// <summary>Origin of a retirement request. This label never grants permission to delete.</summary>
public enum RetirementSource : byte
{
    SalvageExpedition,
    SectorPlanet,
    SectorOrbit,
    AsteroidMagnet,
    Bitrunning,
    SpaceStaging,
    SpaceOriginal,
    UnknownMap,
    UnknownGrid,
    Other,
}

/// <summary>Per-world counters. Moving to Arrival does not change the original source or its age.</summary>
public readonly record struct RetirementSourceSnapshot(RetirementSource Source,
    int Pending, int Deferred, double OldestSeconds, long Completed, long DeletedEntities, long Cancelled);

public sealed partial class StagedMapDeletionSystem
{
    [Dependency] private IConfigurationManager _retirementConfig = default!;
    private readonly RetirementPolicy _policy = new();
    private readonly Dictionary<string, Lane> _cleanupMetrics = new();
    private readonly SourceCounters[] _sources = Enum.GetValues<RetirementSource>()
        .Select(_ => new SourceCounters()).ToArray();
    private SourceCounters? _deletingSource;

    private sealed class SourceCounters
    {
        public readonly LinkedList<TimeSpan> Admissions = new();
        public int Deferred;
        public long Completed, Cancelled, DeletedEntities;
    }

    private RetirementSource IdentifySource(Removal removal, RetirementClass kind)
    {
        if (removal.SpaceStagingMap) return RetirementSource.SpaceStaging;
        if (kind == RetirementClass.SpaceOriginal) return RetirementSource.SpaceOriginal;
        if (HasComp<Content.Server.Salvage.Expeditions.SalvageExpeditionComponent>(removal.Root) ||
            HasComp<Content.Shared._DeepLagoon.Salvage.ExpeditionGroundComponent>(removal.Root))
            return RetirementSource.SalvageExpedition;
        if (HasComp<MapComponent>(removal.Root)) return RetirementSource.UnknownMap;
        if (HasComp<MapGridComponent>(removal.Root)) return RetirementSource.UnknownGrid;
        return RetirementSource.Other;
    }

    // One timestamp per pending root. No entity scans, component references,
    // map names or dynamic metric keys, even when thousands of maps are waiting.
    public RetirementSourceSnapshot[] GetSourceMetrics()
    {
        var result = new RetirementSourceSnapshot[_sources.Length];
        var now = _timing.RealTime;
        for (var i = 0; i < _sources.Length; i++)
        {
            var source = _sources[i];
            var age = source.Admissions.First is { } first ? Math.Max(0, (now - first.Value).TotalSeconds) : 0;
            result[i] = new((RetirementSource)i, source.Admissions.Count, source.Deferred,
                age, source.Completed, source.DeletedEntities, source.Cancelled);
        }
        return result;
    }

    private Lane CleanupCounters(string category)
    {
        if (!_cleanupMetrics.TryGetValue(category, out var lane))
            _cleanupMetrics[category] = lane = new Lane();
        return lane;
    }

    public readonly record struct CleanupSnapshot(string Category, long Admitted, long Completed,
        long Cancelled, double WaitP95Seconds);

    public IEnumerable<CleanupSnapshot> GetCleanupMetrics()
    {
        foreach (var (category, lane) in _cleanupMetrics)
        {
            var wait = lane.Wait[..lane.Samples];
            Array.Sort(wait);
            yield return new(category, lane.Admitted, lane.Completed, lane.Cancelled,
                wait.Length == 0 ? 0 : wait[(int)Math.Ceiling(.95 * wait.Length) - 1]);
        }
    }
    private readonly Lane[] _lanes = Enumerable.Range(0, RetirementPolicy.ClassCount).Select(_ => new Lane()).ToArray();
    private LinkedList<Removal> PriorityQueue => _lanes[(int)RetirementClass.Arrival].Ready;
    private long _nextOrder;
    private Lane? _deleting;
    private TimeSpan _nextQueueReport;
    private bool _logSummaries;
    private long _lastCompleted;
    private long _lastDeleted;
    private long _lastAdmitted;
    private long _lastCancelled;
    private double _lastBudget;
    private double _lastWork;
    public bool SplitQueuesEnabled { get; private set; }
    public bool ThrottleSpaceCaptures => SplitQueuesEnabled && _policy.ThrottleSpaceCaptures;
    public double GrantedBudgetMs { get; private set; }
    public long DeniedSlices { get; private set; }
    internal const int MaxSmallFinalizations = 4;
    private const int SmallChildLimit = 64;

    private sealed class Lane
    {
        public readonly LinkedList<Removal> Ready = new();
        // Separate from the runnable list: retries and round-robin rotation
        // must not erase the age of the oldest pending request.
        public readonly LinkedList<Removal> Pending = new();
        public LinkedListNode<Removal>? Aging;
        public readonly LinkedList<Removal> Reserved = new();
        public readonly Dictionary<string, long> Reasons = new();
        public readonly double[] Wait = new double[256];
        public int SampleIndex, Samples, Deferred;
        public long Admitted, Promoted, Completed, Cancelled, DeletedEntities, Branches;
        public double WorkMs, BudgetMs;
        public TimeSpan NextWarning;

        public void Block(string reason) => Reasons[reason] = Reasons.GetValueOrDefault(reason) + 1;
        public void RecordWait(TimeSpan wait)
        {
            Wait[SampleIndex] = Math.Max(0, wait.TotalSeconds);
            SampleIndex = (SampleIndex + 1) % Wait.Length;
            Samples = Math.Min(Wait.Length, Samples + 1);
        }

        public double Oldest(TimeSpan now) =>
            Pending.First is { } first ? Math.Max(0, (now - first.Value.Entered).TotalSeconds) : 0;
    }

    private void InitializeQueues()
    {
        Subs.CVar(_retirementConfig, RetirementCVars.SplitQueues, enabled =>
        {
            SplitQueuesEnabled = enabled;
            _policy.Reset();
        }, true);
        Subs.CVar(_retirementConfig, MonoCVars.CleanupLog, value => _logSummaries = value, true);
        _nextQueueReport = _timing.RealTime + TimeSpan.FromMinutes(1);
        EntityManager.EntityDeleted += CountRetiredEntity;
    }

    // Count real lifecycle completions, including children of an atomic branch.
    // Comparing global entity counts instead would lose simultaneous spawns.
    private void CountRetiredEntity(Entity<MetaDataComponent> entity)
    {
        if (_deleting != null)
            _deleting.DeletedEntities++;
        if (_deletingSource != null)
            _deletingSource.DeletedEntities++;
    }

    // Reading the fixed set of lanes avoids a world scan and the percentile
    // copies in GetQueueMetrics. Deferred entries are included in pending.
    public void CollectMemoryDiagnostics(Action<string, long> add)
    {
        long deleted = 0;
        foreach (var lane in _lanes)
            deleted += lane.DeletedEntities;

        var maps = _lanes[(int)RetirementClass.LargeMap];
        add("retirement.pending", PendingCount);
        add("retirement.deferred", DeferredCount);
        add("retirement.completed_total", CompletedCount);
        add("retirement.deleted_entities_total", deleted);
        add("retirement.maps_pending", maps.Pending.Count);
        add("retirement.maps_ready", maps.Ready.Count);
        add("retirement.maps_oldest_s", (long) maps.Oldest(_timing.RealTime));
        add("retirement.maps_work_ms_total", (long) maps.WorkMs);
        add("retirement.maps_deferred", maps.Deferred);
        add("retirement.maps_deleted_entities_total", maps.DeletedEntities);
        add("retirement.protection_scans_total", ProtectionScans);
        add("retirement.indexed_checks_total", IndexedChecks);
        add("retirement.index_builds_total", IndexBuilds);
        add("retirement.direct_subtree_checks_total", DirectSubtreeChecks);
        add("retirement.denied_slices_total", DeniedSlices);
    }

    public RetirementQueueSnapshot[] GetQueueMetrics()
    {
        var result = new RetirementQueueSnapshot[_lanes.Length];
        for (var i = 0; i < _lanes.Length; i++)
        {
            var lane = _lanes[i];
            var wait = lane.Wait[..lane.Samples];
            Array.Sort(wait);
            double Percentile(double p) => wait.Length == 0 ? 0 : wait[(int)Math.Ceiling(p * wait.Length) - 1];
            result[i] = new((RetirementClass)i, lane.Pending.Count, lane.Deferred, lane.Admitted, lane.Promoted,
                lane.Completed, lane.Cancelled, lane.DeletedEntities, lane.Branches, lane.Oldest(_timing.RealTime),
                Percentile(.5), Percentile(.95), lane.WorkMs, lane.BudgetMs, new Dictionary<string, long>(lane.Reasons));
        }
        return result;
    }

    private RetirementClass Classify(Removal removal)
    {
        if (IsEmptyStage(removal))
            return RetirementClass.EmptyStage;
        if (EntityManager.System<SpaceChunkSystem>().IsRetiring(removal.Root))
            return RetirementClass.SpaceOriginal;
        if (HasComp<MapComponent>(removal.Root))
            return RetirementClass.LargeMap;
        if (removal.DefeatedDrone || removal.SmallGrid)
            return RetirementClass.SmallGridOrDrone;
        return RetirementClass.Ordinary;
    }

    private bool IsSmallGrid(EntityUid root) => HasComp<MapGridComponent>(root) && !HasComp<MapComponent>(root)
        && TryComp(root, out TransformComponent? transform) && transform.ChildCount <= SmallChildLimit;

    private void EnterLane(Removal removal, RetirementClass kind)
    {
        var lane = _lanes[(int)kind];
        removal.Kind = kind;
        removal.Entered = _timing.RealTime;
        removal.AgeNode = lane.Pending.AddLast(removal);
        lane.Aging ??= removal.AgeNode;
        removal.WaitRecorded = false;
        lane.Admitted++;
    }

    private void MakeReady(LinkedListNode<Removal> node)
    {
        var removal = node.Value;
        removal.Order = ++_nextOrder;
        var lane = _lanes[(int)removal.Kind];
        lane.Ready.AddLast(node);
        if (removal.Aged && removal.ReservedNode == null)
            removal.ReservedNode = lane.Reserved.AddLast(removal);
    }

    private static void RemoveReservation(Removal removal)
    {
        if (removal.ReservedNode is not { } reserved) return;
        reserved.List!.Remove(reserved);
        removal.ReservedNode = null;
    }

    private static void LeaveLane(Removal removal, Lane lane)
    {
        if (lane.Aging == removal.AgeNode) lane.Aging = removal.AgeNode.Next;
        lane.Pending.Remove(removal.AgeNode);
        RemoveReservation(removal);
        removal.Aged = false;
    }

    private void AdvanceAge(Lane lane, TimeSpan now)
    {
        // Walk admissions, not the ready head: a rotated or retried old job
        // can sit behind thousands of newer jobs. Bound work after a long pause
        // to one new reservation per class and scheduling step.
        if (lane.Aging is not { } node || now - node.Value.Entered < RetirementPolicy.ReservedAge)
            return;
        lane.Aging = node.Next;
        var removal = node.Value;
        removal.Aged = true;
        if (_roots[removal.Root].List == lane.Ready)
            removal.ReservedNode = lane.Reserved.AddLast(removal);
    }

    private void Promote(LinkedListNode<Removal> node)
    {
        var removal = node.Value;
        if (!_roots.TryGetValue(removal.Root, out var current) || current != node ||
            removal.Kind == RetirementClass.Arrival)
            return;

        var from = _lanes[(int)removal.Kind];
        LeaveLane(removal, from);
        from.Promoted++;
        if (_deferredRoots.Contains(removal.Root))
        {
            from.Deferred--;
            _lanes[(int)RetirementClass.Arrival].Deferred++;
        }
        EnterLane(removal, RetirementClass.Arrival);
        if (node.List == _waiting)
        {
            _waiting.Remove(node);
            _priorityRetries.Enqueue(node, removal.RetryAt);
        }
        else if (node.List == from.Ready)
        {
            from.Ready.Remove(node);
            MakeReady(node);
        }
        // A callback may already have deferred this priority node into the heap.
    }

    private bool HasReadyBackground()
    {
        for (var i = 0; i < (int)RetirementClass.Arrival; i++)
            if (_lanes[i].Ready.Count > 0) return true;
        return false;
    }

    private Removal? NextBackground()
    {
        if (!SplitQueuesEnabled)
        {
            // Merge at most five ordered heads. A live toggle keeps FIFO order,
            // retry deadlines and in-progress depth-first traversals unchanged.
            Removal? first = null;
            for (var i = 0; i < (int)RetirementClass.Arrival; i++)
                if (_lanes[i].Ready.First is { } head && (first == null || head.Value.Order < first.Order))
                    first = head.Value;
            return first;
        }

        var ready = 0;
        var promoted = 0;
        var overdue = 0;
        var now = _timing.RealTime;
        for (var i = 0; i < RetirementPolicy.WeightedCount; i++)
        {
            var lane = _lanes[i];
            AdvanceAge(lane, now);
            if (lane.Ready.First is not { } head) continue;
            ready |= 1 << i;
            var age = now - head.Value.Entered;
            if (age >= RetirementPolicy.PromotionAge) promoted |= 1 << i;
            if (lane.Reserved.Count != 0) overdue |= 1 << i;
        }
        // Technical maps never consume a weighted class, but a continuous
        // stream of them must still yield to other ready roots.
        var stage = _lanes[(int)RetirementClass.EmptyStage].Ready.First;
        if (_policy.PreferStage(stage != null, ready != 0))
            return stage!.Value;
        var selected = _policy.Select(ready, promoted | overdue, overdue);
        if (selected < 0) return null;
        var queue = _lanes[selected];
        if (!_policy.ReservedTurn || queue.Reserved.First is not { } reserved)
            return queue.Ready.First!.Value;

        // A whole burst on the same oversized old root would starve its peers.
        // Rotate on each attempt, including protected jobs, without changing FIFO.
        queue.Reserved.RemoveFirst();
        queue.Reserved.AddLast(reserved);
        return reserved.Value;
    }

    // Sample only when an automatic dungeon is due. PendingCount alone
    // cannot distinguish an empty transport map from a 25k-entity grid.
    // Protected roots cannot drain until their owner leaves. Counting those
    // could suspend automatic events for the remainder of the round.
    internal long PendingMapChildren()
    {
        if (_roots.Count == 0) return 0;
        bool Runnable(EntityUid map) => IsPending(map) && !_deferredRoots.Contains(map);
        long children = 0;
        var maps = AllEntityQuery<MapComponent, TransformComponent>();
        while (maps.MoveNext(out var uid, out _, out var map))
            if (Runnable(uid)) children += map.ChildCount;
        var grids = AllEntityQuery<MapGridComponent, TransformComponent>();
        while (grids.MoveNext(out var grid, out _, out var transform))
            if (transform.MapUid is { } parent && grid != parent && Runnable(parent))
                children += transform.ChildCount;
        return children;
    }

    private void ObserveQueues()
    {
        if (SplitQueuesEnabled)
        {
            var chunks = EntityManager.System<SpaceChunkSystem>();
            _policy.ObservePressure(chunks.RetiringRoots, chunks.RetiringEntities);
            var maps = _lanes[(int)RetirementClass.LargeMap];
            _policy.ObserveMaps(maps.Ready.Count, maps.Ready.First is { } head
                ? _timing.RealTime - head.Value.Entered
                : TimeSpan.Zero);
        }
        var now = _timing.RealTime;
        if (now < _nextQueueReport) return;
        _nextQueueReport = now + TimeSpan.FromMinutes(1);
        long deleted = 0, admitted = 0, cancelled = 0;
        double work = 0;
        for (var i = 0; i < _lanes.Length; i++)
        {
            var lane = _lanes[i];
            deleted += lane.DeletedEntities;
            admitted += lane.Admitted - lane.Promoted;
            cancelled += lane.Cancelled;
            work += lane.WorkMs;
            if (lane.Oldest(now) < RetirementPolicy.WarningAge.TotalSeconds || now < lane.NextWarning) continue;
            lane.NextWarning = now + TimeSpan.FromMinutes(5);
            Log.Warning($"Retirement backlog: class={(RetirementClass)i} oldest={lane.Pending.First!.Value.Root} oldest_s={lane.Oldest(now):F0} pending={lane.Pending.Count} deferred={lane.Deferred} completed={lane.Completed} entities={lane.DeletedEntities}");
        }
        if (_logSummaries && (_roots.Count > 0 || admitted != _lastAdmitted ||
            CompletedCount != _lastCompleted || cancelled != _lastCancelled))
        {
            Log.Info($"Retirement summary: admitted={admitted - _lastAdmitted} completed={CompletedCount - _lastCompleted} cancelled={cancelled - _lastCancelled} deleted_entities={deleted - _lastDeleted} pending={PendingCount} deferred={DeferredCount} work_ms={work - _lastWork:F2} granted_ms={GrantedBudgetMs - _lastBudget:F2} throttle={ThrottleSpaceCaptures} boost_maps={_policy.BoostMaps} map_backlog={_policy.MapBacklog} denied_slices_total={DeniedSlices}");
            foreach (var source in GetSourceMetrics())
            {
                if (source.Pending == 0 && source.Completed == 0 && source.Cancelled == 0) continue;
                Log.Info($"Retirement source={source.Source} pending={source.Pending} deferred={source.Deferred} oldest_s={source.OldestSeconds:F0} completed={source.Completed} deleted_entities={source.DeletedEntities} cancelled={source.Cancelled}");
            }
        }
        _lastCompleted = CompletedCount;
        _lastDeleted = deleted;
        _lastAdmitted = admitted;
        _lastCancelled = cancelled;
        _lastWork = work;
        _lastBudget = GrantedBudgetMs;
    }

    private readonly struct StepTimer(StagedMapDeletionSystem system, RetirementClass kind, long start, long deadline) : IDisposable
    {
        public void Dispose()
        {
            var end = Stopwatch.GetTimestamp();
            var lane = system._lanes[(int)kind];
            var elapsed = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
            lane.WorkMs += elapsed;
            lane.BudgetMs += Stopwatch.GetElapsedTime(start, Math.Max(start, Math.Min(end, deadline))).TotalMilliseconds;
            if (system.SplitQueuesEnabled && (int)kind < RetirementPolicy.WeightedCount)
                system._policy.Charge(elapsed);
            else if (system._policy.MapBacklog && kind == RetirementClass.Arrival)
                system._policy.ChargeArrival(elapsed);
        }
    }
}
