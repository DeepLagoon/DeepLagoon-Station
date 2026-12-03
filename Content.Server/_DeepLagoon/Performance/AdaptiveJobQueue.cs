using Robust.Shared.CPUJob.JobQueues.Queues;

namespace Content.Server._DeepLagoon.Performance;

/// <summary>Cooperative CPU jobs still yield themselves; the queue cannot preempt an atomic ECS operation.</summary>
public sealed class AdaptiveJobQueue(double normalSeconds = .002) : JobQueue
{
    public double BudgetSeconds { get; set; } = normalSeconds;
    public override double MaxTime => BudgetSeconds;
}
