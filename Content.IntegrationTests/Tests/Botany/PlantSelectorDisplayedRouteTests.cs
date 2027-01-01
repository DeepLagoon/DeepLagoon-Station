using System.Collections.Generic;
using System.Linq;
using Content.Client.Botany.UI;
using Content.Server.Botany.Systems;
using Content.Shared.Botany;
using Content.Shared.Botany.Selector.Effects;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorDisplayedRouteTests
{
    private static SelectorWindowModel Model()
    {
        var ids = new[] { "root", "left", "right1", "right2", "goal", "side" };
        var map = new BotanySelectorState
        {
            RoundSeed = "displayed-route", SpeciesId = "potato",
            Nodes = ids.Select(n => new SelectorNodeWire(n,
                n == "root" ? SelectorWireKind.Root : SelectorWireKind.Minor,
                0, 0, 0, 0, null, null, n, false, "")).ToArray(),
            Edges = [new("root", "left"), new("left", "goal"), new("root", "right1"),
                new("right1", "right2"), new("right2", "goal"), new("root", "side")],
        }.ToMap();
        var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, null, null, null, null, false);
        var model = new SelectorWindowModel();
        model.SetSnapshot(new SelectorWindowSnapshot("s", "p", "r", 1, map, "Potato",
            new GameGenomeBaseline("potato", null, stats, null), stats, null, null, 0, ["root"], 10000, true));
        return model;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DoubleClickOnlyBuysDisplayedBranch(bool targetWasAlreadyPlanned)
    {
        var model = Model();
        model.Toggle("side", false);
        model.Toggle("right1", false);
        model.Toggle("right2", false);
        if (targetWasAlreadyPlanned)
            model.Toggle("goal", false);
        var before = model.Plan.ToArray();
        // The native gesture undoes its provisional first click before confirming.
        var undo = model.Toggle("goal", targetWasAlreadyPlanned);
        Assert.That(undo, Is.Not.Null);
        undo!();
        var request = model.BeginQuote(SelectorConfirmMode.Path, "goal");
        Assert.That(request, Is.Not.Null);
        Assert.That(request!.OrderedPlan, Is.EqualTo(new[] { "right1", "right2", "goal" }));
        Assert.That(request.ExpectedOrderedPath, Is.EqualTo(request.OrderedPlan));
        Assert.That(request.ExpectedCost.ToString(), Is.EqualTo("30"));
        Assert.That(model.Plan, Is.EqualTo(before));
    }

    [Test]
    public void AuthorityRepricesOnlyRequestedBranchAndRejectsMissingLinks()
    {
        var map = Model().Snapshot!.Map;
        var view = GenomePurchaseGate.TryCreateView(map, 1, null, null, null, null)!;
        var branch = new[] { "right1", "right2", "goal" };
        var quote = GenomePurchaseGate.Prepare(view, new(view.Identity, branch, "goal"), 100);
        Assert.That(quote.Ready, Is.True);
        Assert.That(quote.Quote!.Steps.Select(s => s.NodeId), Is.EqualTo(branch));
        Assert.That(quote.Quote.Cost.ToString(), Is.EqualTo("30"));
        Assert.That(GenomePurchaseGate.Prepare(view, new(view.Identity, branch, "goal"), 29).Ready, Is.False);
        Assert.That(GenomePurchaseGate.Prepare(view, new(view.Identity, ["right2", "goal"], "goal"), 100).Ready, Is.False);
    }

    [Test]
    public void NoDraftStillQuotesDirectShortestPath()
    {
        var model = Model();
        var request = model.BeginQuote(SelectorConfirmMode.Path, "goal");
        Assert.That(request!.OrderedPlan, Is.EqualTo(new[] { "left", "goal" }));
        Assert.That(request.ExpectedCost.ToString(), Is.EqualTo("20"));
    }
}