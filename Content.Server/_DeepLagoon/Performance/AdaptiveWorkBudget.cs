using System.Diagnostics;

namespace Content.Server._DeepLagoon.Performance;

public enum AdaptiveWorkKind { Generation, NpcPlanning, MapDeletion, Appraisal, CleanupManager, LostFound }

/// <summary>
/// Cooperative tick-thread deadlines. Cleanup keeps its normal per-update time
/// even if simulation has already overrun. Each lane pays for its own callbacks,
/// including overruns. No credit or debt survives the next Begin.
/// </summary>
public sealed class AdaptiveWorkBudget(Func<long>? timestamp = null)
{
    internal const double MapDeletionSeconds = .004;
    internal const double MaintenanceSeconds = .001;
    private const int LaneCount = (int) AdaptiveWorkKind.LostFound + 1;
    private readonly Func<long> _timestamp = timestamp ?? Stopwatch.GetTimestamp;
    private readonly long[] _spent = new long[LaneCount];
    private readonly bool[] _running = new bool[LaneCount];
    private readonly double[] _sliceSeconds = new double[LaneCount];
    private long _sequence;
    private long _generationLimit, _planningLimit, _used, _tickDeadline;
    private bool _enabled;

    public double PreviousMilliseconds { get; private set; }
    public double UsedMilliseconds => _used * 1000.0 / Stopwatch.Frequency;
    public double BudgetMilliseconds => (_generationLimit + _planningLimit) * 1000.0 / Stopwatch.Frequency
        + (MapDeletionSeconds + 3 * MaintenanceSeconds) * 1000;
    public int Deferred { get; private set; }

    // Only the optional batching of finalizations needs live tick headroom.
    internal bool HasBatchHeadroom => _tickDeadline - _timestamp() > Stopwatch.Frequency / 500;

    public void Begin(bool enabled, double factor, double measuredTickMs)
    {
        PreviousMilliseconds = UsedMilliseconds;
        _sequence++;
        _enabled = enabled;

        // Only subtract the work being adapted. The normal cleanup load is
        // part of this tick's cost estimate and cannot be lent to other jobs.
        var previousAdaptive = _spent[(int) AdaptiveWorkKind.Generation] + _spent[(int) AdaptiveWorkKind.NpcPlanning];
        var core = Math.Max(0, measuredTickMs - previousAdaptive * 1000.0 / Stopwatch.Frequency);
        var milliseconds = Math.Min(4 * factor, Math.Max(.5, 1000.0 / 30 - core - 2));
        var allowance = Math.Max(1, (long)(milliseconds * Stopwatch.Frequency / 1000));
        // Preserve the original 4/16 and 3/16 shares of the adaptive window.
        _generationLimit = enabled ? allowance * 4 / 16 : (long)(.002 * Stopwatch.Frequency);
        _planningLimit = enabled ? allowance * 3 / 16 : (long)(.004 * Stopwatch.Frequency);
        Array.Clear(_spent);
        Array.Clear(_running);
        Array.Clear(_sliceSeconds);
        _used = 0;
        Deferred = 0;
        _tickDeadline = _timestamp() + Stopwatch.Frequency / 30;
    }

    public Slice Acquire(AdaptiveWorkKind kind, double normalSeconds)
    {
        var index = (int)kind;
        var start = _timestamp();
        if (_running[index]) throw new InvalidOperationException("Background lane cannot be re-entered");
        var requested = (long)(normalSeconds * Stopwatch.Frequency);
        var limit = kind switch
        {
            AdaptiveWorkKind.Generation => _enabled ? _generationLimit : requested,
            AdaptiveWorkKind.NpcPlanning => _enabled ? _planningLimit : requested,
            AdaptiveWorkKind.MapDeletion => (long)(MapDeletionSeconds * Stopwatch.Frequency),
            _ => (long)(MaintenanceSeconds * Stopwatch.Frequency),
        };
        // With adaptation off each system owns its original per-update slice.
        var available = Math.Min(requested, _enabled ? limit - _spent[index] : limit);
        if (_enabled && kind is (AdaptiveWorkKind.Generation or AdaptiveWorkKind.NpcPlanning))
        {
            // Even if cleanup or core simulation ran late, advance each
            // adaptive lane once per four ticks on separate turns.
            var remaining = _tickDeadline - start;
            var turn = kind == AdaptiveWorkKind.Generation ? 0 : 1;
            if (_spent[index] == 0 && _sequence % 4 == turn)
                remaining = Math.Max(remaining, Math.Max(1, Stopwatch.Frequency / 10000));
            available = Math.Min(available, remaining);
        }

        if (available <= 0) { Deferred++; return default; }
        _running[index] = true;
        _sliceSeconds[index] = available / (double)Stopwatch.Frequency;
        return new Slice(this, index, start, available);
    }

    public double SliceSeconds(AdaptiveWorkKind kind) => _sliceSeconds[(int)kind];

    private void Complete(int kind, long start)
    {
        var elapsed = Math.Max(0, _timestamp() - start);
        _spent[kind] += elapsed;
        _used += elapsed;
        _running[kind] = false;
        _sliceSeconds[kind] = 0;
    }

    public readonly struct Slice : IDisposable
    {
        private readonly AdaptiveWorkBudget? _owner;
        private readonly int _kind;
        private readonly long _start, _ticks;
        public long Deadline => _start + _ticks;
        public double Seconds => _ticks / (double)Stopwatch.Frequency;
        public bool Granted => _owner != null;
        internal Slice(AdaptiveWorkBudget owner, int kind, long start, long ticks)
        { _owner = owner; _kind = kind; _start = start; _ticks = ticks; }
        public void Dispose() => _owner?.Complete(_kind, _start);
    }
}
