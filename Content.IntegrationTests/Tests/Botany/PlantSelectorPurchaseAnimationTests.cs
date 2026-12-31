using System;
using System.Linq;
using Content.Client.Botany.UI;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorPurchaseAnimationTests
{
    private static readonly string[] Nodes = { "root", "a", "b", "c", "d", "x", "y" };
    private static readonly SelectorMapEdge[] Edges =
    {
        new("root", "a"), new("b", "root"), new("a", "b"), new("c", "a"), new("b", "c"), new("c", "d"), new("x", "y")
    };

    [Test]
    public void PendingPulseNeverClaimsOwnedAndCannotCompleteWithoutActualOwnership()
    {
        var animation = new SelectorPurchaseAnimation();
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a", "c" }), Is.True);
        animation.Advance(.22f);
        Assert.That(animation.TrySample(0, out var pulse), Is.True);
        Assert.That(pulse.Confirmed, Is.False);
        Assert.That(pulse.Start, Is.GreaterThanOrEqualTo(0f));
        Assert.That(pulse.End, Is.LessThanOrEqualTo(1f));
        Assert.That(animation.Complete(new[] { "a", "c" }, new[] { "root" }), Is.False);
        Assert.That(animation.SegmentCount, Is.Zero);
        Assert.That(animation.TrySample(0, out _), Is.False);
    }

    [Test]
    public void SuccessFillsFromOwnedInOrderAndFadesWithoutExtendingGameWait()
    {
        var animation = new SelectorPurchaseAnimation();
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a", "c" }), Is.True);
        animation.Advance(.5f);
        Assert.That(animation.Complete(new[] { "a", "c" }, new[] { "root", "a", "c" }), Is.True);
        animation.Advance(.07f);
        Assert.That(animation.TrySample(0, out var first), Is.True);
        Assert.That(first.Confirmed, Is.True);
        Assert.That(first.From, Is.EqualTo("root"));
        Assert.That(first.To, Is.EqualTo("a"));
        Assert.That(first.End, Is.InRange(.01f, .99f));
        Assert.That(animation.TrySample(1, out _), Is.False);
        animation.Advance(.17f);
        Assert.That(animation.TrySample(0, out var full), Is.True);
        Assert.That(full.End, Is.EqualTo(1f));
        Assert.That(animation.TrySample(1, out var next), Is.True);
        Assert.That(next.From, Is.EqualTo("a"));
        Assert.That(next.To, Is.EqualTo("c"));
        Assert.That(next.Confirmed, Is.True);
        animation.Advance(.16f);
        Assert.That(animation.TrySample(1, out var fade), Is.True);
        Assert.That(fade.End, Is.EqualTo(1f));
        Assert.That(fade.Alpha, Is.InRange(.01f, .99f));
        animation.Advance(.09f);
        Assert.That(animation.SegmentCount, Is.Zero);
    }

    [Test]
    public void BranchesAnimateOnlyTheOrderedReachableForestNotItsChordsOrUnrelatedEdges()
    {
        var animation = new SelectorPurchaseAnimation();
        var order = new[] { "a", "b", "c", "d" };
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, order), Is.True);
        Assert.That(animation.Complete(order, new[] { "root" }.Concat(order)), Is.True);
        animation.Advance(.36f);
        Assert.That(animation.SegmentCount, Is.EqualTo(4));
        var actual = Enumerable.Range(0, animation.SegmentCount).Select(i =>
        {
            Assert.That(animation.TrySample(i, out var stroke), Is.True);
            return stroke.From + ">" + stroke.To;
        });
        Assert.That(actual, Is.EqualTo(new[] { "root>a", "root>b", "a>c", "c>d" }));
    }

    [Test]
    public void InvalidOrCanceledRequestCannotProduceLateGreen()
    {
        var animation = new SelectorPurchaseAnimation();
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "x" }), Is.False);
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a", "a" }), Is.False);
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a", "c" }), Is.True);
        Assert.That(animation.Complete(new[] { "a" }, new[] { "root", "a" }), Is.False);
        Assert.That(animation.SegmentCount, Is.Zero);
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a" }), Is.True);
        animation.Cancel();
        Assert.That(animation.Complete(new[] { "a" }, new[] { "root", "a" }), Is.False);
        Assert.That(animation.TrySample(0, out _), Is.False);
    }

    [Test]
    public void TimeoutAndAuthoritativeResetClearTheOverlay()
    {
        var animation = new SelectorPurchaseAnimation();
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a" }), Is.True);
        animation.Advance(5.6f);
        Assert.That(animation.SegmentCount, Is.Zero);
        Assert.That(animation.Complete(new[] { "a" }, new[] { "root", "a" }), Is.False);
        Assert.That(animation.Begin(Nodes, Edges, new[] { "root" }, new[] { "a" }), Is.True);
        Assert.That(animation.Complete(new[] { "a" }, new[] { "root", "a" }), Is.True);
        animation.ObserveOwned(new System.Collections.Generic.HashSet<string> { "root" });
        Assert.That(animation.SegmentCount, Is.Zero);
    }

    [Test]
    public void FortyNodeChainStillCompletesWithinHalfASecond()
    {
        var animation = new SelectorPurchaseAnimation();
        var nodes = Enumerable.Range(0, 41).Select(i => "node" + i).ToArray();
        var edges = Enumerable.Range(1, 40).Select(i => new SelectorMapEdge(nodes[i - 1], nodes[i])).ToArray();
        Assert.That(animation.Begin(nodes, edges, nodes.Take(1), nodes.Skip(1).ToArray()), Is.True);
        Assert.That(animation.Complete(nodes.Skip(1), nodes), Is.True);
        animation.Advance(.19f);
        Assert.That(animation.TrySample(0, out var first), Is.True);
        Assert.That(first.Confirmed, Is.True);
        Assert.That(animation.TrySample(39, out _), Is.False);
        animation.Advance(.18f);
        Assert.That(animation.TrySample(39, out var last), Is.True);
        Assert.That(last.End, Is.EqualTo(1f));
        animation.Advance(.12f);
        Assert.That(animation.SegmentCount, Is.Zero);
    }
}
