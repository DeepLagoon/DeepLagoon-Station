using System.Collections.Generic;
using System.Linq;
using Content.Server._DeepLagoon.Diagnostics;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Server;

[TestFixture]
public sealed class PerformanceWorldCensusTests
{
    [Test]
    public void ScanCanYieldAcrossEditsAndSparsePagesWithoutRepeatingAnId()
    {
        var index = new CensusIndex();
        foreach (var id in new[] {1, 63, 64, 4095, 4096, 4097, 8291, 2000000})
            index.Add(id);
        var end = index.LastId;
        long cursor = 1;
        Assert.That(index.Probe(ref cursor, end).Id, Is.EqualTo(1));
        index.Remove(1);
        index.Remove(63);
        index.Remove(8291);
        index.Add(4097);
        index.Add(2000001);
        var ids = new List<int>();
        var probes = 0;
        while (cursor <= end && ++probes < 1000)
        {
            var id = index.Probe(ref cursor, end);
            if (id.IsValid()) ids.Add(id.Id);
        }
        Assert.That(probes, Is.LessThan(1000));
        Assert.That(ids, Is.EqualTo(new[] {64, 4095, 4096, 4097, 2000000}));
    }

    private static void Add(PerformanceWorldCensus census, int id, int amount)
    {
        for (var i = 0; i < amount; i++)
            census.Add(new EntityUid(id), new EntityUid(id + 100), "Type" + id, true, i == 0, 3,
                static key => ("Group" + key.Id, key.Id == 102 ? "protected" : null));
    }

    [Test]
    public void CompareBothDirectionsIncludingFullyRemovedGroupsAndReturnOnlyLeaders()
    {
        var before = new PerformanceWorldCensus { Finished = 12 };
        var after = new PerformanceWorldCensus { Finished = 20 };
        Add(before, 1, 18);
        Add(before, 2, 2);
        Add(after, 2, 13);
        Add(after, 3, 10);
        Assert.That(before.Rank(null).Maps.Rows.All(r => r.Change == null), Is.True);

        var snapshot = after.Rank(before);
        before.Clear();
        Assert.That(snapshot.Previous, Is.EqualTo(12));
        Assert.That(snapshot.Counted, Is.EqualTo(23));
        Assert.That(snapshot.Prototypes.Rows.Single(row => row.Name == "Type1").Change, Is.EqualTo(-18));
        Assert.That(snapshot.Maps.Rows.Single(row => row.Name == "Group3").Change, Is.EqualTo(10));
        var grid = snapshot.Grids.Rows.Single(row => row.Name == "Group102");
        Assert.That(grid.Change, Is.EqualTo(11));
        Assert.That(grid.Deferred, Is.EqualTo("protected"));
        Assert.That(grid.Physics, Is.EqualTo(13));
        Assert.That(grid.Awake, Is.EqualTo(1));
        Assert.That(grid.ContactEnds, Is.EqualTo(39L));

        for (var i = 4; i < 2500; i++)
            Add(after, i, 1);
        var many = after.Rank(new PerformanceWorldCensus());
        Assert.That(many.Prototypes.Rows.Length, Is.LessThanOrEqualTo(6 * PerformanceWorldCensus.Leaders));
        Assert.That(many.Maps.Limited, Is.True);
        Assert.That(many.Maps.Rows.All(r => r.Change == null), Is.True);
    }
}
