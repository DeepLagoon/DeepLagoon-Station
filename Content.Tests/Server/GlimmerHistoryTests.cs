using System.Collections.Generic;
using System.Linq;
using Content.Server.Psionics.Glimmer;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class GlimmerHistoryTests
{
    [Test]
    public void TrimmingPreservesTheCurrentValueAndAllFourGraphs()
    {
        var history = new GlimmerHistory();
        var original = new List<int>();
        Assert.That(history.Snapshot(), Is.Empty);
        for (var i = 1; i <= 8001; i++)
        {
            var value = i * 31 % 997;
            history.Add(value);
            original.Add(value);
            if (i > 3 && i % 100 is not (0 or 1 or 49 or 99))
                continue;

            var actual = history.Snapshot();
            Assert.That(history.Count, Is.LessThanOrEqualTo(1500));
            Assert.That(actual[^1], Is.EqualTo(value));
            foreach (var width in new[] { 1, 10, 50, 100 })
                Assert.That(Graph(actual, width), Is.EqualTo(Graph(original, width)));

            actual.Clear();
            Assert.That(history.Count, Is.Positive);
        }
    }

    private static int[] Graph(List<int> values, int width) =>
        values.Chunk(width).Select(bucket => bucket.Sum() / bucket.Length).TakeLast(15).ToArray();
}
