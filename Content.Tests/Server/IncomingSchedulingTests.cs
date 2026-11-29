using System.Collections.Generic;
using System.Linq;
using Content.Server._DeepLagoon.Performance;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Server;

[TestFixture]
public sealed class IncomingSchedulingTests
{
    [TestCase(1)]
    [TestCase(15)]
    [TestCase(30)]
    public void EveryLiveEntityRunsExactlyOncePerPeriodIncludingAfterRateChanges(int period)
    {
        var buckets = new TickEntityBuckets();
        var expected = Enumerable.Range(1, 120).Select(i => new EntityUid(i)).ToHashSet();
        foreach (var uid in expected) buckets.Add(uid);
        var deleted = new EntityUid(10);
        buckets.Remove(deleted);
        expected.Remove(deleted);
        var batch = new List<EntityUid>();
        foreach (var rate in new[] { period, period + 2, 1 })
        {
            var seen = new List<EntityUid>();
            for (uint tick = 0; tick < rate; tick++)
            {
                buckets.Collect(tick, rate, batch);
                seen.AddRange(batch);
            }
            Assert.That(seen, Is.EquivalentTo(expected));
            Assert.That(seen.Count, Is.EqualTo(expected.Count));
        }
    }
}
