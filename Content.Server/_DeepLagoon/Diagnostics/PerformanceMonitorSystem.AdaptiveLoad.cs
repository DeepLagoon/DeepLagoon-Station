using System.Diagnostics;
using System.Linq;
using Content.Server._DeepLagoon.Performance;
using Content.Shared._DeepLagoon.Performance;

namespace Content.Server._DeepLagoon.Diagnostics;

public sealed partial class PerformanceMonitorSystem
{
    private IEnumerable<PerformanceMetric> AdaptiveMetrics()
    {
        var adaptive = EntityManager.System<AdaptiveLoadSystem>();
        yield return new("adaptive.enabled", adaptive.Enabled ? 1 : 0);
        yield return new("adaptive.level", adaptive.Level);
        yield return new("adaptive.tps", adaptive.Tps);
        yield return new("adaptive.work_ms", adaptive.TickWorkMs);
        yield return new("adaptive.recovery_tps", adaptive.RecoveryTps);
        yield return new("adaptive.recovery_work_ms", adaptive.RecoveryWorkMs);
        yield return new("adaptive.queued_generations", adaptive.QueuedGenerations);
        yield return new("adaptive.freeze_inactive", adaptive.FreezeInactive ? 1 : 0);
    }

    public (double Physics, double Pvs, double Atmosphere, double Npc)? AdaptivePhaseCosts()
    {
        if (_summaryAt == 0 || Stopwatch.GetElapsedTime(_summaryAt).TotalSeconds > Math.Max(10, _summary.GetValueOrDefault("window_s") * 2.5))
            return null;
        var phases = ReadPhaseDurations(_summary, true);
        if (phases.Physics == null && phases.GameState == null) return null;
        return (phases.Physics ?? 0, phases.GameState ?? 0,
            _systems.Where(s => s.Name.Contains("AtmosphereSystem", StringComparison.Ordinal)).Sum(s => s.AverageMs),
            _systems.Where(s => s.Name.Contains("NPCSystem", StringComparison.Ordinal)).Sum(s => s.AverageMs));
    }

    public void RecordAdaptiveLoad(string line)
    {
        if (_journalEnabled) _journal.Report(_ticker.RoundId, _utcBase + _clock.RealTime.TotalSeconds, "adaptive_load", line);
        foreach (var viewer in _viewers) viewer.StateDirty();
    }
}
