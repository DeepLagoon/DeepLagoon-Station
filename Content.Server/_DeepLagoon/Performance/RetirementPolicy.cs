using Robust.Shared.Configuration;

namespace Content.Server._DeepLagoon.Performance;

[CVarDefs]
public sealed class RetirementCVars
{
    public static readonly CVarDef<bool> SplitQueues =
        CVarDef.Create("cleanup.retirement_queues_enabled", true, CVar.SERVERONLY);
}

public enum RetirementClass : byte
{
    SmallGridOrDrone,
    SpaceOriginal,
    Ordinary,
    LargeMap,
    EmptyStage,
    Arrival,
}

/// <summary>
/// Split background time between runnable lanes. The first four enum values index
/// the weights. Arrivals and empty transport maps have separate bounded turns.
/// </summary>
internal sealed class RetirementPolicy
{
    internal const int WeightedCount = (int)RetirementClass.EmptyStage;
    internal const int ClassCount = (int)RetirementClass.Arrival + 1;
    internal static readonly TimeSpan PromotionAge = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan ReservedAge = TimeSpan.FromMinutes(15);
    internal static readonly TimeSpan WarningAge = TimeSpan.FromMinutes(30);
    private static readonly int[] Shares = [45, 30, 15, 10];
    private readonly double[] _credit = new double[WeightedCount];
    private readonly int[] _weights = new int[WeightedCount];
    private int _totalWeight;
    private int _overdueCursor;
    private int _turn;
    private int _active = -1;
    private int _steps;
    private double _spentMs;
    private bool _extra;
    internal bool ReservedTurn => _extra;

    public bool BoostSpace { get; private set; }
    public bool BoostMaps { get; private set; }
    public bool MapBacklog { get; private set; }
    internal const int MaxEmptyStagesPerUpdate = 4;
    internal const int ArrivalStepLimit = 64;
    private const int StageBurst = MaxEmptyStagesPerUpdate * 3;
    private const int BackgroundTurns = 32;
    private int _stages;
    private int _beforeStages;
    internal const double ArrivalTimeLimitMs = AdaptiveWorkBudget.MapDeletionSeconds * 1000 / 2;
    private bool _yieldArrival;
    private double _arrivalMs;
    private int _arrivalSteps;

    // A continuous stream of empty staging maps used to get twelve
    // attempts after *each* ordinary branch. Alternate bounded bursts
    // while both sides are runnable. Never save a claim on an idle lane.
    public bool PreferStage(bool stageReady, bool backgroundReady)
    {
        if (!stageReady || !backgroundReady)
            _stages = _beforeStages = 0;
        return stageReady && _beforeStages == 0;
    }

    public void AttemptStage()
    {
        if (++_stages < StageBurst) return;
        _stages = 0;
        _beforeStages = BackgroundTurns;
    }

    public void ObserveMaps(int ready, TimeSpan headAge)
    {
        // Waiting for a protected body or flight is not runnable pressure.
        BoostMaps = ready >= 4 || ready > 0 && headAge >= TimeSpan.FromMinutes(1);
        MapBacklog = ready >= 16 || ready > 0 && headAge >= PromotionAge;
    }

    // Finalizing a normal grid or map ends the update, even if part of the
    // slice remains. Serve a waiting player first, then leave at least half
    // the step slots and a separate turn for background jobs. If one slow
    // arrival exhausted the deadline, let background run first next time.
    public void BeginUpdate()
    {
        _arrivalMs = 0;
        _arrivalSteps = _yieldArrival ? ArrivalStepLimit : 0;
        _yieldArrival = false;
    }

    public bool ChooseArrival()
    {
        if (_arrivalSteps >= ArrivalStepLimit || _arrivalMs >= ArrivalTimeLimitMs)
        {
            _yieldArrival = false;
            return false;
        }

        _arrivalSteps++;
        _yieldArrival = true;
        return true;
    }

    public void ChargeArrival(double elapsedMs) => _arrivalMs += elapsedMs;

    // A single large basalt dungeon had ~25k direct grid children. Wait for
    // half a dungeon of remaining work before reopening automatic admission.
    internal static bool DeferDungeon(long children, bool waiting) =>
        waiting ? children > 12000 : children >= 24000;

    public bool ThrottleSpaceCaptures { get; private set; }
    private double _previousFill;

    public void ObservePressure(int roots, int entities)
    {
        var fill = Math.Max(roots / 128d, entities / 16384d);
        BoostSpace = fill >= .75;
        if (fill < .75)
            ThrottleSpaceCaptures = false;
        else if (fill >= .90 && fill > _previousFill)
            ThrottleSpaceCaptures = true;
        _previousFill = fill;
    }

    public void Reset()
    {
        Array.Clear(_credit);
        _active = -1;
        _turn = _overdueCursor = 0;
        _stages = _beforeStages = 0;
        BoostMaps = MapBacklog = _yieldArrival = false;
        ObservePressure(0, 0);
    }

    // Keep a short burst on the same tree so the protection index can be reused.
    // Never let a burst overflow the shared tick deadline. An expensive callback
    // counts against its lane even when it overruns a whole tick.
    public int Select(int ready, int promoted, int overdue)
    {
        if (_active >= 0 && (ready & (1 << _active)) != 0 && _steps < 16 && _spentMs < .5)
            return _active;

        _steps = 0;
        _spentMs = 0;
        _active = -1;
        _extra = false;
        _totalWeight = 0;
        if (BoostSpace)
            promoted |= 1 << (int)RetirementClass.SpaceOriginal;
        for (var i = 0; i < WeightedCount; i++)
        {
            if ((ready & (1 << i)) == 0)
            {
                _credit[i] = 0;
                _weights[i] = 0;
                continue;
            }

            var weight = Shares[i];
            // Under a sustained map backlog, allocate 60% of ordinary
            // weighted time to maps before any age or space promotions.
            if (i == (int)RetirementClass.LargeMap && BoostMaps)
                weight = MapBacklog ? 135 : 45;
            if ((promoted & (1 << i)) != 0)
                weight *= 2;
            _weights[i] = weight;
            _totalWeight += weight;
            if (_active < 0 || _credit[i] > _credit[_active])
                _active = i;
        }

        // Every fourth burst is a reserved turn, independent of existing time
        // debt, for a different overdue lane. The other turns remain weighted.
        if (++_turn % 4 == 0 && (ready & overdue) != 0)
        {
            for (var offset = 0; offset < WeightedCount; offset++)
            {
                var i = (_overdueCursor + offset) % WeightedCount;
                if ((ready & overdue & (1 << i)) == 0)
                    continue;
                _overdueCursor = (i + 1) % WeightedCount;
                _extra = true;
                _active = i;
                break;
            }
        }
        return _active;
    }

    public void Charge(double elapsedMs)
    {
        if (_beforeStages > 0) _beforeStages--;
        _steps++;
        _spentMs += elapsedMs;
        if (_extra || _active < 0)
            return;

        // Cap a single scheduling debt, not the measured cost. A GC pause
        // must never exclude an entire class for minutes after recovery.
        var charge = Math.Clamp(elapsedMs, .0001, 4);
        for (var i = 0; i < WeightedCount; i++)
            _credit[i] += charge * _weights[i] / _totalWeight;
        _credit[_active] -= charge;
    }
}
