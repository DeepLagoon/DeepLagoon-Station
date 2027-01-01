using System.Linq;
using System.Threading;
using Content.Server._DeepLagoon.Performance;
using Content.Shared.Salvage.Expeditions;

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    private sealed record DeferredGeneration(SpawnSalvageMissionJob Job, CancellationTokenSource Cancellation, TimeSpan Since);
    private readonly Queue<DeferredGeneration> _adaptiveGenerationQueue = new();
    private readonly HashSet<SpawnSalvageMissionJob> _adaptiveDeferred = new();
    private TimeSpan _nextAdaptiveGeneration;

    private void ResetAdaptiveGenerationQueue()
    {
        foreach (var queued in _adaptiveGenerationQueue)
        {
            queued.Cancellation.Cancel();
            if (_adaptiveDeferred.Contains(queued.Job)) _salvageJobs.Remove((queued.Job, queued.Cancellation));
            if (queued.Job.CoordinatesDisk is { } disk && Exists(disk)) QueueDel(disk);
        }
        _adaptiveGenerationQueue.Clear(); _adaptiveDeferred.Clear(); _nextAdaptiveGeneration = TimeSpan.Zero;
        EntityManager.System<AdaptiveLoadSystem>().QueuedGenerations = 0;
    }

    public int GenerationQueuePosition(EntityUid station)
    {
        var position = 0;
        foreach (var queued in _adaptiveGenerationQueue)
        {
            if (queued.Cancellation.IsCancellationRequested || !_adaptiveDeferred.Contains(queued.Job)) continue;
            position++;
            if (queued.Job.Station == station) return position;
        }
        return 0;
    }

    public string GenerationQueueStatus(EntityUid station)
        => GenerationQueuePosition(station) is var position && position > 0
            ? $"Очередь подготовки планет: {position}. Ожидание свободных ресурсов сервера." : "";

    private void EnqueueAdaptiveGeneration(SpawnSalvageMissionJob job, CancellationTokenSource cancellation)
    {
        var adaptive = EntityManager.System<AdaptiveLoadSystem>();
        if (adaptive.Level < 3 && _adaptiveGenerationQueue.Count == 0)
        { _salvageQueue.EnqueueJob(job); return; }
        _adaptiveDeferred.Add(job);
        _adaptiveGenerationQueue.Enqueue(new(job, cancellation, _timing.RealTime));
        NotifyGenerationQueue();
    }

    private void NotifyGenerationQueue()
    {
        EntityManager.System<AdaptiveLoadSystem>().QueuedGenerations = _adaptiveDeferred.Count;
        foreach (var queued in _adaptiveGenerationQueue)
            if (_adaptiveDeferred.Contains(queued.Job) && TryComp<SalvageExpeditionDataComponent>(queued.Job.Station, out var data))
                UpdateConsoles(queued.Job.Station, data);
    }

    public bool CancelDeferredGeneration(EntityUid station)
    {
        var found = false;
        foreach (var pending in _adaptiveGenerationQueue)
        {
            if (pending.Job.Station != station || !_adaptiveDeferred.Remove(pending.Job)) continue;
            pending.Cancellation.Cancel();
            _salvageJobs.Remove((pending.Job, pending.Cancellation));
            if (pending.Job.CoordinatesDisk is { } disk && Exists(disk)) QueueDel(disk);
            found = true;
        }
        if (found && TryComp<SalvageExpeditionDataComponent>(station, out var data))
        {
            data.ActiveMission = 0;
            UpdateConsoles(station, data);
        }
        if (found) NotifyGenerationQueue();
        return found;
    }

    private void ProcessAdaptiveGenerationQueue()
    {
        var adaptive = EntityManager.System<AdaptiveLoadSystem>();
        var changed = false;
        var started = 0;
        while (_adaptiveGenerationQueue.TryPeek(out var queued))
        {
            if (!_adaptiveDeferred.Contains(queued.Job) || queued.Cancellation.IsCancellationRequested || !Exists(queued.Job.Station))
            {
                _adaptiveGenerationQueue.Dequeue(); _adaptiveDeferred.Remove(queued.Job);
                queued.Cancellation.Cancel(); _salvageJobs.Remove((queued.Job, queued.Cancellation));
                if (queued.Job.CoordinatesDisk is { } disk && Exists(disk)) QueueDel(disk);
                changed = true; continue;
            }
            if (started >= (adaptive.Enabled ? 1 : 8)) break;
            if (adaptive.Level >= 3)
            {
                if (_timing.RealTime < _nextAdaptiveGeneration || _salvageJobs.Any(p =>
                        !_adaptiveDeferred.Contains(p.Job) && p.Job.Status != Robust.Shared.CPUJob.JobQueues.JobStatus.Finished)) break;
                var maxWait = _cfgManager.GetCVar(AdaptiveLoadCVars.MaximumQueueWait);
                var waited = (_timing.RealTime - queued.Since).TotalSeconds;
                if (adaptive.Tps < 28 && waited < (float.IsFinite(maxWait) ? Math.Clamp(maxWait, 1, 300) : 30)) break;
            }
            _adaptiveGenerationQueue.Dequeue(); _adaptiveDeferred.Remove(queued.Job);
            _salvageQueue.EnqueueJob(queued.Job); changed = true; started++;
            _nextAdaptiveGeneration = _timing.RealTime + TimeSpan.FromSeconds(adaptive.Level >= 4 ? 3 : 1);
        }
        if (changed) NotifyGenerationQueue();
    }
}
