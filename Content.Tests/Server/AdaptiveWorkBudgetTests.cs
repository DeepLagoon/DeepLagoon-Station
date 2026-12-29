using System;
using System.Diagnostics;
using Content.Server._DeepLagoon.Performance;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class AdaptiveWorkBudgetTests
{
    [TestCase(1, 5)]
    [TestCase(.85, 32)]
    [TestCase(.65, 36)]
    [TestCase(.45, 50)]
    [TestCase(.25, 70)]
    [TestCase(.125, 1000)]
    public void CleanupAlwaysReceivesNormalTimeAndOnlySpendsPerformedWork(double factor, double measured)
    {
        long clock = 0;
        var budget = new AdaptiveWorkBudget(() => clock);
        var lanes = new[]
        {
            AdaptiveWorkKind.MapDeletion, AdaptiveWorkKind.Appraisal,
            AdaptiveWorkKind.CleanupManager, AdaptiveWorkKind.LostFound,
        };

        for (var tick = 0; tick < 16; tick++)
        {
            budget.Begin(true, factor, measured);
            clock += Stopwatch.Frequency; // The simulation already missed the deadline.
            Assert.That(budget.HasBatchHeadroom, Is.False);
            foreach (var kind in lanes)
            {
                var seconds = kind == AdaptiveWorkKind.MapDeletion ? .004 : .001;
                using (var first = budget.Acquire(kind, .01))
                {
                    Assert.That(first.Seconds, Is.EqualTo(seconds).Within(1.0 / Stopwatch.Frequency));
                    clock += Stopwatch.Frequency / 2000;
                }

                using (var rest = budget.Acquire(kind, .01))
                {
                    Assert.That(rest.Seconds, Is.EqualTo(seconds - .0005).Within(2.0 / Stopwatch.Frequency));
                    clock = rest.Deadline;
                }

                using var exhausted = budget.Acquire(kind, .01);
                Assert.That(exhausted.Granted, Is.False);
            }

            Assert.That(budget.UsedMilliseconds, Is.EqualTo(7).Within(.001));
        }
    }

    [Test]
    public void ExpensiveMapBranchCannotBorrowFromMaintenanceOrAccumulateDebt()
    {
        long clock = 0;
        var budget = new AdaptiveWorkBudget(() => clock);
        budget.Begin(true, .125, 80);
        using (var slice = budget.Acquire(AdaptiveWorkKind.MapDeletion, .004))
        {
            Assert.That(slice.Granted, Is.True);
            clock += Stopwatch.Frequency / 10;
        }

        Assert.That(budget.UsedMilliseconds, Is.EqualTo(100).Within(.001));
        using (var exhausted = budget.Acquire(AdaptiveWorkKind.MapDeletion, .004))
            Assert.That(exhausted.Granted, Is.False);
        using (var appraisal = budget.Acquire(AdaptiveWorkKind.Appraisal, .001))
            Assert.That(appraisal.Seconds, Is.EqualTo(.001).Within(1.0 / Stopwatch.Frequency));

        budget.Begin(true, .125, 80);
        Assert.That(budget.PreviousMilliseconds, Is.EqualTo(100).Within(.001));
        using var next = budget.Acquire(AdaptiveWorkKind.MapDeletion, .004);
        Assert.That(next.Seconds, Is.EqualTo(.004).Within(1.0 / Stopwatch.Frequency));
    }

    [Test]
    public void ContinuousCleanupAndMissedDeadlinesCannotStarveNpcPlanningOrGeneration()
    {
        long clock = 0;
        var budget = new AdaptiveWorkBudget(() => clock);
        for (var cycle = 0; cycle < 30; cycle++)
        {
            var generations = 0;
            var plans = 0;
            for (var tick = 0; tick < 4; tick++)
            {
                budget.Begin(true, .125, 70);
                clock += Stopwatch.Frequency / 30;
                using (var cleanup = budget.Acquire(AdaptiveWorkKind.MapDeletion, .004))
                    clock = cleanup.Deadline;
                using (var generation = budget.Acquire(AdaptiveWorkKind.Generation, .002))
                {
                    if (generation.Granted) generations++;
                    clock += (long)(generation.Seconds * Stopwatch.Frequency);
                }
                using (var planning = budget.Acquire(AdaptiveWorkKind.NpcPlanning, .004))
                {
                    if (planning.Granted) plans++;
                    clock += (long)(planning.Seconds * Stopwatch.Frequency);
                }
            }

            Assert.That(generations, Is.EqualTo(1));
            Assert.That(plans, Is.EqualTo(1));
        }
    }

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
        var turns = new int[Enum.GetValues<AdaptiveWorkKind>().Length];
        for (var tick = 0; tick < 8; tick++)
        {
            budget.Begin(true, .125, 70);
            clock += Stopwatch.Frequency; // Core workload exhausted the tick deadline.
            for (var i = 0; i < turns.Length; i++)
            {
                using var slice = budget.Acquire((AdaptiveWorkKind)i, .001);
                if (!slice.Granted) continue;
                turns[i]++;
                clock = slice.Deadline;
            }
        }
        Assert.That(turns, Is.All.Positive);
        Assert.That(turns[(int)AdaptiveWorkKind.MapDeletion], Is.EqualTo(8));
        Assert.That(turns[(int)AdaptiveWorkKind.Generation], Is.EqualTo(2));
    }

    [TestCase(1.0, 20)]
    [TestCase(.125, 70)]
    public void MaintenanceAndAdaptiveJobsRemainWithinTheirCombinedLimits(double factor, double tick)
    {
        long clock = 0;
        var budget = new AdaptiveWorkBudget(() => clock);
        budget.Begin(true, factor, tick);
        foreach (var kind in Enum.GetValues<AdaptiveWorkKind>())
        {
            using var slice = budget.Acquire(kind, .01);
            Assert.That(slice.Granted, Is.True);
            if (kind == AdaptiveWorkKind.MapDeletion)
                Assert.That(slice.Seconds, Is.EqualTo(.004).Within(1.0 / Stopwatch.Frequency));
            clock = slice.Deadline;
        }
        Assert.That(budget.UsedMilliseconds, Is.LessThanOrEqualTo(budget.BudgetMilliseconds));
        Assert.That(budget.BudgetMilliseconds, Is.EqualTo(7 + 1.75 * factor).Within(1e-3));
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
