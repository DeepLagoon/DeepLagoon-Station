using System;
using System.Collections.Generic;
using System.IO;
using Content.Server._Mono.ShipRepair;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ShipRepairLineageStoreTests
{
    [Test]
    public void ReplacementGenerationSurvivesReopeningAndRejectsAnOldWriter()
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, ".local", "codex", "repair-lineage-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "lineages.db");
        var identity = Guid.NewGuid();
        try
        {
            using (var first = new ShipRepairLineageStore(path)) first.Advance(new Dictionary<Guid, long> { [identity] = 0 });
            using var reopened = new ShipRepairLineageStore(path);
            Assert.That(reopened.Read()[identity], Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => reopened.Advance(new Dictionary<Guid, long> { [identity] = 0 }));
            Assert.That(reopened.Read()[identity], Is.EqualTo(1));
            reopened.Advance(new Dictionary<Guid, long> { [identity] = 1 });
            Assert.That(reopened.Read()[identity], Is.EqualTo(2));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Test]
    public void AConflictingElementRollsBackTheWholeRepairBatch()
    {
        using var store = new ShipRepairLineageStore(":memory:");
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        store.Advance(new Dictionary<Guid, long> { [first] = 0 });
        Assert.Throws<InvalidOperationException>(() => store.Advance(new Dictionary<Guid, long> { [second] = 0, [first] = 0 }));
        Assert.That(store.Read().ContainsKey(second), Is.False, "A partially written plan must not invalidate another original");
        Assert.That(store.Read()[first], Is.EqualTo(1));
    }
}
