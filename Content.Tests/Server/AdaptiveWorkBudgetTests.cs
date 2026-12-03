using System;
using System.Diagnostics;
using Content.Server._DeepLagoon.Performance;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class AdaptiveWorkBudgetTests
{
    [Test]
    public void EarlierLaneCannotConsumeReservationsAndNextTickRestoresThem()
    {
        long clock = 0;
        var budget = new AdaptiveWorkBudget(() => clock);
        budget.Begin(true, 1, 20);
        using (var generation = budget.Acquire(AdaptiveWorkKind.Generation, .01))
        {
            Assert.That(generation.Seconds, Is.EqualTo(.001).Within(1.0 / Stopwatch.Frequency));
            clock = generation.Deadline;
        }
        using (var exhausted = budget.Acquire(AdaptiveWorkKind.Generation, .01))
            Assert.That(exhausted.Granted, Is.False);
        using (var cleanup = budget.Acquire(AdaptiveWorkKind.MapDeletion, .01))
        {
            Assert.That(cleanup.Granted, Is.True);
            clock = cleanup.Deadline;
        }
        budget.Begin(true, 1, 20);
        using var next = budget.Acquire(AdaptiveWorkKind.Generation, .01);
        Assert.That(next.Granted, Is.True);
    }

    [Test]
    public void AtomicOverrunIsChargedAndAllLanesProgressAfterExpiredDeadlines()
    {
        long clock = 0;
        var budget = new AdaptiveWorkBudget(() => clock);
        budget.Begin(true, .125, 70);
        using (var atomic = budget.Acquire(AdaptiveWorkKind.Generation, .002))
        {
            Assert.That(atomic.Granted, Is.True);
            clock += Stopwatch.Frequency / 100; // Uninterruptible ten-millisecond callback.
        }
        Assert.That(budget.UsedMilliseconds, Is.GreaterThan(budget.BudgetMilliseconds));
        var turns = new bool[4];
        for (var tick = 0; tick < 4; tick++)
        {
            budget.Begin(true, .125, 70);
            clock += Stopwatch.Frequency; // Core workload exhausted the tick deadline.
            for (var i = 0; i < turns.Length; i++)
            {
                using var slice = budget.Acquire((AdaptiveWorkKind)i, .001);
                if (!slice.Granted) continue;
                turns[i] = true;
                clock = slice.Deadline;
            }
        }
        Assert.That(turns, Is.All.True);
    }

    [Test]
    public void DisabledBudgetKeepsNormalAllowanceAndRejectsRecursiveLane()
    {
        var budget = new AdaptiveWorkBudget(() => 0);
        budget.Begin(false, 1, 1000);
        using var slice = budget.Acquire(AdaptiveWorkKind.NpcPlanning, .004);
        Assert.That(slice.Seconds, Is.EqualTo(.004).Within(1.0 / Stopwatch.Frequency));
        Assert.Throws<InvalidOperationException>(() => budget.Acquire(AdaptiveWorkKind.NpcPlanning, .004));
    }
}
