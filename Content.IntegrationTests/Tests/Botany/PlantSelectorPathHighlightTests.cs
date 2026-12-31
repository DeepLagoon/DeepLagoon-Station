using System;
using System.Linq;
using Content.Client.Botany.UI;
using Content.Shared.Botany;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorPathHighlightTests
{
    private static SelectorWindowModel CreateModel(params string[] owned)
    {
        var ids = new[] { "root", "a", "b", "c", "d", "e", "f", "x", "y" };
        var map = new BotanySelectorState
        {
            RoundSeed = "highlight-test",
            SpeciesId = "potato",
            Nodes = ids.Select(id => new SelectorNodeWire(id,
                id == "root" ? SelectorWireKind.Root : SelectorWireKind.Minor,
                0, 0, 0, 0, null, null, id, false, "")).ToArray(),
            // Deliberately reverse some endpoint orders; topology is undirected.
            Edges = new SelectorEdgeWire[]
            {
                new("a", "root"), new("root", "b"), new("b", "a"), new("a", "c"), new("c", "b"),
                new("c", "d"), new("b", "e"), new("e", "c"), new("f", "e"), new("x", "y")
            }
        }.ToMap();
        var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, null, null, null, null, false);
        var baseline = new GameGenomeBaseline("potato", null, stats, null);
        var model = new SelectorWindowModel();
        model.SetSnapshot(new SelectorWindowSnapshot("session", "sample", "revision", 1, map, "Potato",
            baseline, stats, null, null, 0, owned.Length == 0 ? new[] { "root" } : owned, 10000, true));
        return model;
    }

    private static string[] Highlights(SelectorWindowModel model) => model.PlanEdges()
        .Select(e => string.CompareOrdinal(e.From, e.To) <= 0 ? $"{e.From}-{e.To}" : $"{e.To}-{e.From}")
        .OrderBy(e => e, StringComparer.Ordinal).ToArray();

    [Test]
    public void TriangleAndDiamondIncludeAllActualConnectionsButNoUnplannedEdges()
    {
        var model = CreateModel();
        model.Toggle("a", false);
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "a-root" }));
        model.Toggle("b", false);
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "a-root", "b-root", "a-b" }));
        model.Toggle("c", false);
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "a-root", "b-root", "a-b", "a-c", "b-c" }));
        Assert.That(model.Plan, Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(model.PlanQuote()!.Cost.ToString(), Is.EqualTo("30"));
    }

    [Test]
    public void RemoveDropsIncidentConnectionsOnlyAndUndoRestoresEveryLink()
    {
        var model = CreateModel();
        model.Toggle("a", false);
        model.Toggle("b", false);
        model.Toggle("d", false); // a-c-d automatically chosen from the connected set
        var before = Highlights(model);
        var remove = model.Toggle("a", true);
        Assert.That(model.Plan, Is.EqualTo(new[] { "b", "c", "d" }));
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "b-root", "b-c", "c-d" }));
        Assert.That(remove, Is.Not.Null);
        remove!();
        Assert.That(Highlights(model), Is.EqualTo(before));
        model.Toggle("c", true);
        Assert.That(model.Plan, Is.EqualTo(new[] { "a", "b" }), "The disconnected d is also removed.");
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "a-root", "b-root", "a-b" }));
    }

    [Test]
    public void OwnedBridgeIsNotRecoloredAndOwnedToPlanLinksAreAllIncluded()
    {
        var model = CreateModel("root", "a");
        model.Toggle("b", false);
        model.Toggle("c", false);
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "b-root", "a-b", "a-c", "b-c" }));
        Assert.That(Highlights(model), Does.Not.Contain("a-root"), "Owned-to-owned keeps the studied style.");
        Assert.That(model.Plan, Is.EqualTo(new[] { "b", "c" }));
    }

    [Test]
    public void ReadOnlyRouteQueriesAndBranchUndoDoNotChangeHighlightOrPurchase()
    {
        var model = CreateModel();
        model.Toggle("a", false);
        model.Toggle("b", false);
        model.Toggle("c", false);
        var before = Highlights(model);
        var ordered = model.Plan.ToArray();
        var cost = model.PlanQuote()!.Cost;
        // Hover/inspection must not toggle the draft or recalculate an alternate forest.
        _ = model.PathQuote("d");
        _ = model.PathQuote("x");
        _ = model.PathQuote("c");
        Assert.That(Highlights(model), Is.EqualTo(before));
        Assert.That(model.Plan, Is.EqualTo(ordered));
        Assert.That(model.PlanQuote()!.Cost, Is.EqualTo(cost));
        Assert.That(model.Toggle("x", false), Is.Null, "Disconnected node cannot join the plan.");
        var add = model.Toggle("f", false);
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "a-root", "b-root", "a-b", "a-c", "b-c", "b-e", "c-e", "e-f" }));
        Assert.That(add, Is.Not.Null);
        add!();
        Assert.That(Highlights(model), Is.EqualTo(before));
        Assert.That(model.Plan, Is.EqualTo(ordered));
        Assert.That(model.PlanQuote()!.Cost, Is.EqualTo(cost));
        model.Rollback();
        Assert.That(Highlights(model), Is.Empty);
    }

    [Test]
    public void NewOwnedNodesOnSnapshotReclassifyTheirLinksWithoutChangingOtherDraftNodes()
    {
        var model = CreateModel();
        model.Toggle("a", false);
        model.Toggle("b", false);
        model.Toggle("c", false);
        model.SetSnapshot(model.Snapshot! with { Revision = "next", StateVersion = 2, Owned = new[] { "root", "a" } });
        Assert.That(model.Plan, Is.EqualTo(new[] { "b", "c" }));
        Assert.That(Highlights(model), Is.EquivalentTo(new[] { "b-root", "a-b", "a-c", "b-c" }));
        Assert.That(model.PlanQuote()!.Cost.ToString(), Is.EqualTo("20"));
    }
}
