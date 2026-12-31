using System.Collections.Immutable;
using System.Linq;
namespace Content.Shared.Botany.Selector.Map;

public enum NodeKind { Root, Minor, Major, Keystone, Transition, Unique }

public sealed record GenomeProperty(string Id, NodeKind Kind);
public sealed record SpeciesTransition(string FromSpeciesId, string ToSpeciesId);

// Angle is measured clockwise from the positive x-axis in tenths of a degree.
public readonly record struct MapPosition(int Arm, int Ring, int AngleTenths, int Radius);

public sealed record GenomeNode(
    string Id, NodeKind Kind, MapPosition Position, string? PropertyId, string? TargetSpeciesId);

// Traversal is undirected. From/To provide stable serialization order only.
public readonly record struct GenomeEdge(string From, string To);

public sealed class GenomeMap
{
    internal GenomeMap(string roundSeed, string speciesId, List<GenomeNode> nodes, List<GenomeEdge> edges)
    {
        RoundSeed = roundSeed;
        SpeciesId = speciesId;
        Nodes = ImmutableArray.CreateRange(nodes);
        Edges = ImmutableArray.CreateRange(edges);
    }

    // Owned by this immutable map, not a static species ID. A new round, transition,
    // decoded network map, or differently configured unique set gets a fresh index.
    private ImmutableDictionary<string, GenomeNode>? _nodesById;
    public ImmutableDictionary<string, GenomeNode> NodesById =>
        _nodesById ??= Nodes.ToImmutableDictionary(node => node.Id, StringComparer.Ordinal);
    private GenomePurchase.Graph? _purchaseGraph;
    internal GenomePurchase.Graph PurchaseGraph => _purchaseGraph ??= new(this);

    public string RoundSeed { get; }
    public string SpeciesId { get; }
    public IReadOnlyList<GenomeNode> Nodes { get; }
    public IReadOnlyList<GenomeEdge> Edges { get; }
}
