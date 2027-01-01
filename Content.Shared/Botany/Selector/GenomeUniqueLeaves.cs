using System;
using System.Collections.Generic;
using System.Linq;

namespace Content.Shared.Botany.Selector.Map;

/// <summary>Configured unique properties are independent of the ordinary map. They share
/// authoritative progress metadata but never have edges or participate in route planning.</summary>
public static class GenomeUniqueLeaves
{
    public static GenomeMap AttachConfiguredLeaves(GenomeMap ordinary, IEnumerable<GenomeProperty> enabled)
    {
        var configured = enabled.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
        if (configured.Length == 0)
            return ordinary;
        if (configured.Any(p => p.Kind != NodeKind.Unique || string.IsNullOrWhiteSpace(p.Id)) ||
            configured.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != configured.Length ||
            ordinary.Nodes.Any(n => n.Kind == NodeKind.Unique))
            throw new ArgumentException("Unique leaves must be explicitly configured once with distinct properties.", nameof(enabled));

        var anchors = ordinary.Nodes.Where(n => n.Kind is NodeKind.Minor or NodeKind.Major or NodeKind.Keystone)
            .OrderBy(n => n.Id, StringComparer.Ordinal).ToArray();
        if (anchors.Length == 0)
            throw new ArgumentException("Unique leaves require an existing ordinary graph.", nameof(ordinary));
        var nodes = ordinary.Nodes.ToList();
        var edges = ordinary.Edges.ToList();
        var radius = nodes.Max(n => n.Position.Radius);
        var ring = nodes.Max(n => n.Position.Ring);
        // Put rare nodes in distinct corners, outside the ordinary graph's full
        // bounding circle. Rotation is stable for the round/species and never adds links.
        var rotation = new MapRandom(ordinary.RoundSeed, ordinary.SpeciesId + ":unique-corners").Next(4);
        var cornerRadius = checked((int)Math.Ceiling(Math.Sqrt(2) * (radius + 120)));
        for (var i = 0; i < configured.Length; i++)
        {
            var property = configured[i];
            var random = new MapRandom(ordinary.RoundSeed, ordinary.SpeciesId + ":unique:" + property.Id);
            var anchor = anchors[random.Next(anchors.Length)];
            var corner = (rotation + i) % 4;
            var id = "unique-" + property.Id;
            if (nodes.Any(n => n.Id == id))
                throw new ArgumentException("Unique node ID collides with existing graph.", nameof(enabled));
            var position = new MapPosition(anchor.Position.Arm, checked(ring + i + 1),
                450 + 900 * corner, checked(cornerRadius + i / 4 * 220));
            nodes.Add(new(id, NodeKind.Unique, position, property.Id, null));
        }
        return new GenomeMap(ordinary.RoundSeed, ordinary.SpeciesId, nodes, edges);
    }
}
