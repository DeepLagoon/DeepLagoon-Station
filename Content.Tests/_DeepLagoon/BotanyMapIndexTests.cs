using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;
using NUnit.Framework;

namespace Content.Tests._DeepLagoon;

[TestFixture]
public sealed class BotanyMapIndexTests
{
    [Test]
    public void SameRoundUniqueOverlayAndNewRoundCannotShareTopology()
    {
        static GenomeMap Make(string round) => GenomeMapGenerator.Generate(round, "tomato",
            [new("tomato", "blue")], EffectCatalog.GeneratorProperties);
        var ordinary = Make("round-a");
        var ordinaryIndex = ordinary.NodesById;
        var overlay = GenomeUniqueLeaves.AttachConfiguredLeaves(ordinary, [new("sleep", NodeKind.Unique)]);
        var next = Make("round-b");
        var owned = new HashSet<string>(StringComparer.Ordinal) { "root" };
        const string unique = "unique-sleep";
        Assert.That(ordinary.NodesById, Is.SameAs(ordinaryIndex));
        Assert.That(ordinary.NodesById.ContainsKey(unique), Is.False);
        Assert.That(overlay.NodesById.ContainsKey(unique), Is.True);
        Assert.That(next.NodesById.ContainsKey(unique), Is.False);
        Assert.That(next.NodesById, Is.Not.SameAs(ordinary.NodesById));
        Assert.That(GenomePurchase.QuotePathRequirements(ordinary, owned, [unique], unique).Error,
            Is.EqualTo(PurchaseError.UnknownNode));
        Assert.That(GenomePurchase.QuotePathRequirements(overlay, owned, [unique], unique).Error,
            Is.EqualTo(PurchaseError.UniqueUnavailable));
        // Repeated reads of distinct immutable maps with matching species IDs cannot change
        // tie-breaks or give the ordinary route an extra price step for an owned unique.
        var ids = ordinary.Nodes.Select(node => node.Id).ToArray();
        var extendedOwned = new HashSet<string>(owned, StringComparer.Ordinal) { unique };
        foreach (var target in ids.Where(id => id != "root"))
        {
            var a = GenomePurchase.QuotePathRequirements(ordinary, owned, ids, target);
            var b = GenomePurchase.QuotePathRequirements(overlay, extendedOwned, ids, target);
            Assert.That(a.Accepted, Is.True);
            Assert.That(b.Accepted, Is.True);
            Assert.That(b.Steps, Is.EqualTo(a.Steps));
            Assert.That(b.Cost, Is.EqualTo(a.Cost));
            Assert.That(b.TargetSpeciesId, Is.EqualTo(a.TargetSpeciesId));
        }
    }
}
