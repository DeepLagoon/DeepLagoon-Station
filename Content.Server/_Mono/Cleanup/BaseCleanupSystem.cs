using Content.Shared._Mono.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server._Mono.Cleanup;

public abstract partial class BaseCleanupSystem<TComp> : EntitySystem
    where TComp : IComponent
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;

    protected TimeSpan _cleanupInterval = TimeSpan.FromSeconds(300);
    protected TimeSpan _debugCleanupInterval = TimeSpan.FromSeconds(15);
    protected bool _doDebug;
    protected bool _doLog;

    private readonly LinkedList<EntityUid> _candidates = new();
    private Dictionary<EntityUid, LinkedListNode<EntityUid>> _candidateNodes = new();
    internal int CandidateCapacity => _candidateNodes.EnsureCapacity(0);
    private LinkedListNode<EntityUid>? _nextCandidate;
    private LinkedListNode<EntityUid>? _lastCandidate;

    private TimeSpan _nextCleanup = TimeSpan.Zero;
    private int _queuedCount;
    private TimeSpan _nextSummary;
    // used to track when we should be cleaning up the next entry in our queue
    private TimeSpan _cleanupAccumulator = TimeSpan.Zero;
    private TimeSpan _cleanupDeferDuration;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, MonoCVars.CleanupDebug, val => _doDebug = val, true);
        Subs.CVar(_cfg, MonoCVars.CleanupLog, val => _doLog = val, true);
        EntityManager.ComponentAdded += OnCandidateAdded;
        EntityManager.ComponentRemoved += OnCandidateRemoved;
        EntityManager.AfterEntityFlush += AfterFlush;
    }

    public override void Shutdown()
    {
        EntityManager.ComponentAdded -= OnCandidateAdded;
        EntityManager.ComponentRemoved -= OnCandidateRemoved;
        EntityManager.AfterEntityFlush -= AfterFlush;
        base.Shutdown();
    }

    private void AfterFlush()
    {
        // Removing the final body does not shrink the dictionary. A long
        // round can leave an index sized for millions of physics components.
        // Keep registrations made by any earlier after-flush callback.
        if (_candidateNodes.Count == 0)
            _candidateNodes = new();
        else
            _candidateNodes.TrimExcess();

        _nextCandidate = _lastCandidate = null;
        _cleanupAccumulator = _cleanupDeferDuration = TimeSpan.Zero;
        _nextCleanup = _nextSummary = TimeSpan.Zero;
        _queuedCount = 0;
    }

    private void OnCandidateAdded(AddedComponentEventArgs args)
    {
        if (args.BaseArgs.Component is TComp)
            _candidateNodes.Add(args.BaseArgs.Owner, _candidates.AddLast(args.BaseArgs.Owner));
    }

    private void OnCandidateRemoved(RemovedComponentEventArgs args)
    {
        if (args.BaseArgs.Component is not TComp || !_candidateNodes.Remove(args.BaseArgs.Owner, out var node))
            return;

        if (node == _nextCandidate)
            _nextCandidate = node == _lastCandidate ? null : node.Next;

        if (node == _lastCandidate)
            _lastCandidate = _nextCandidate == null ? null : node.Previous;

        _candidates.Remove(node);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var remaining = int.MaxValue;
        UpdatePeriodicCleanup(frameTime, ref remaining, long.MaxValue);
    }

    protected void UpdatePeriodicCleanup(float frameTime, ref int remaining, long deadline)
    {
        if (_queuedCount > 0 && _timing.RealTime >= _nextSummary)
        {
            if (_doLog)
                Log.Info($"Cleanup queued: system={GetType().Name} accepted={_queuedCount}");
            _queuedCount = 0;
            _nextSummary = _timing.RealTime + TimeSpan.FromMinutes(1);
        }

        if (_nextCandidate != null)
        {
            _cleanupAccumulator += TimeSpan.FromSeconds(frameTime);
            while (remaining > 0 && _nextCandidate is { } candidate && _cleanupAccumulator > _cleanupDeferDuration &&
                   (deadline == long.MaxValue || Stopwatch.GetTimestamp() < deadline))
            {
                remaining--;
                _cleanupAccumulator -= _cleanupDeferDuration;

                _nextCandidate = candidate == _lastCandidate ? null : candidate.Next;
                if (_nextCandidate == null)
                    _lastCandidate = null;

                var uid = candidate.Value;
                if (!TryComp<MetaDataComponent>(uid, out var metadata) || metadata.EntityPaused ||
                    metadata.EntityLifeStage >= EntityLifeStage.Terminating || EntityManager.IsQueuedForDeletion(uid))
                    continue;

                ProcessCleanupCandidate(uid);
            }
            return;
        }

        // we appear to be done with previous queue so try get another
        var curTime = _timing.CurTime;
        if (curTime < _nextCleanup)
            return;
        var interval = !_doDebug ? _cleanupInterval : _debugCleanupInterval;
        _nextCleanup = curTime + interval;

        // Bound this pass to the current tail. Entities created during a pass are visited next time.
        _nextCandidate = _candidates.First;
        _lastCandidate = _candidates.Last;
        _cleanupAccumulator = TimeSpan.Zero;
        if (_candidates.Count != 0)
            _cleanupDeferDuration = interval * 0.9 / _candidates.Count;

        Log.Debug($"Started cleanup pass over {_candidates.Count} candidates, check interval {_cleanupDeferDuration}");
    }

    protected bool CleanupEnt(EntityUid uid)
    {
        if (!QueueCleanupEntity(uid))
            return false;

        // Grid retirement can still be cancelled by ownership, cargo or a returning crew.
        // Count admissions here. Only the retirement worker knows actual completions.
        _queuedCount++;
        return true;
    }

    protected abstract bool ShouldEntityCleanup(EntityUid uid);

    protected virtual void ProcessCleanupCandidate(EntityUid uid)
    {
        if (ShouldEntityCleanup(uid))
            CleanupEnt(uid);
    }

    protected virtual bool QueueCleanupEntity(EntityUid uid) => EntityManager.TryQueueDeleteEntity(uid);
}
