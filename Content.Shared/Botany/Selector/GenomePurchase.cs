using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Content.Shared.Botany.Selector.Map;

public enum PurchaseError
{
    None, InvalidProgress, InvalidBudget, Empty, UnknownNode,
    AlreadyOwned, Disconnected, TransitionMustBeLast, InsufficientFunds, NotPlanned, UniqueUnavailable
}

public sealed record PurchaseStep(string NodeId, BigInteger Cost);

/// <summary>
/// Pure proposal. Cost and Steps are authoritative on success. On insufficient funds
/// they describe the rejected quote; NewOwned always remains empty.
/// NewOwned contains only newly unlocked non-transition IDs, not the existing set.
/// A non-null TargetSpeciesId means reset the previous map; do not apply old node effects.
/// No reagent or plant is changed here.
/// </summary>
public sealed record PurchaseQuote(
    bool Accepted, PurchaseError Error, BigInteger Cost,
    IReadOnlyList<PurchaseStep> Steps, IReadOnlyList<string> NewOwned, string? TargetSpeciesId);

public static class GenomePurchase
{
    private const string Root = "root";
    private const int NormalPriceNodes = 8;

    public static PurchaseQuote QuotePlan(
        GenomeMap map, IReadOnlySet<string> owned,
        IEnumerable<string> orderedPlan, BigInteger available) => QuotePlanCore(map, owned, orderedPlan, available);

    /// <summary>Read-only structural quote and exact cost without inventing a reagent balance.</summary>
    public static PurchaseQuote QuotePlanRequirements(
        GenomeMap map, IReadOnlySet<string> owned, IEnumerable<string> orderedPlan) =>
        QuotePlanCore(map, owned, orderedPlan, null);

    private static PurchaseQuote QuotePlanCore(
        GenomeMap map, IReadOnlySet<string> owned, IEnumerable<string> orderedPlan, BigInteger? available)
    {
        var graph = map.PurchaseGraph;
        if (!graph.IsValidProgress(owned))
            return Reject(PurchaseError.InvalidProgress);
        if (available < 0)
            return Reject(PurchaseError.InvalidBudget);

        var reachable = new HashSet<string>(owned, StringComparer.Ordinal);
        var steps = new List<PurchaseStep>();
        var ordinaryOwned = owned.Count(id => graph.Nodes[id].Kind != NodeKind.Unique);
        BigInteger total = 0;
        string? targetSpecies = null;

        foreach (var id in orderedPlan)
        {
            if (targetSpecies != null)
                return Reject(PurchaseError.TransitionMustBeLast);
            if (id is null || !graph.Nodes.TryGetValue(id, out var node))
                return Reject(PurchaseError.UnknownNode);
            if (reachable.Contains(id))
                return Reject(PurchaseError.AlreadyOwned);
            // Unique purchases use their own reagents, not a mutagen path.
            if (node.Kind == NodeKind.Unique)
                return Reject(PurchaseError.UniqueUnavailable);
            if (!graph.IsAdjacent(id, reachable))
                return Reject(PurchaseError.Disconnected);
            var cost = ProgressiveCost(node.Kind, ordinaryOwned);
            total += cost;
            steps.Add(new(id, cost));
            if (node.Kind == NodeKind.Transition)
                targetSpecies = node.TargetSpeciesId ??
                    throw new InvalidOperationException("Transition node has no target.");
            else
            {
                reachable.Add(id);
                ordinaryOwned++;
            }
        }

        if (steps.Count == 0)
            return Reject(PurchaseError.Empty);
        var quotedSteps = ImmutableArray.CreateRange(steps);
        if (available.HasValue && total > available.Value)
            return new(false, PurchaseError.InsufficientFunds, total, quotedSteps, ImmutableArray<string>.Empty, null);

        return new(true, PurchaseError.None, total, quotedSteps,
            targetSpecies != null ? ImmutableArray<string>.Empty : ImmutableArray.CreateRange(steps.Select(s => s.NodeId)),
            targetSpecies);
    }

    /// <summary>
    /// Find a shortest path using only the already-owned and explicitly planned
    /// nodes. All owned nodes are zero-cost starting points. Species transitions
    /// may end a path but never act as intermediate vertices.
    /// </summary>
    public static PurchaseQuote QuotePath(
        GenomeMap map, IReadOnlySet<string> owned,
        IEnumerable<string> plan, string target, BigInteger available) =>
        QuotePathCore(map, owned, plan, target, available);

    /// <summary>Read-only deterministic shortest-path quote, with no affordability assertion.</summary>
    public static PurchaseQuote QuotePathRequirements(
        GenomeMap map, IReadOnlySet<string> owned, IEnumerable<string> plan, string target) =>
        QuotePathCore(map, owned, plan, target, null);

    private static PurchaseQuote QuotePathCore(
        GenomeMap map, IReadOnlySet<string> owned, IEnumerable<string> plan, string target, BigInteger? available)
    {
        var graph = map.PurchaseGraph;
        if (!graph.IsValidProgress(owned))
            return Reject(PurchaseError.InvalidProgress);
        if (available < 0)
            return Reject(PurchaseError.InvalidBudget);
        if (target is null || !graph.Nodes.ContainsKey(target))
            return Reject(PurchaseError.UnknownNode);
        if (owned.Contains(target))
            return Reject(PurchaseError.AlreadyOwned);
        if (graph.Nodes[target].Kind == NodeKind.Unique)
            return Reject(PurchaseError.UniqueUnavailable);

        var allowed = new HashSet<string>(owned, StringComparer.Ordinal);
        foreach (var id in plan)
        {
            if (id is null || !graph.Nodes.ContainsKey(id))
                return Reject(PurchaseError.UnknownNode);
            allowed.Add(id);
        }
        if (!allowed.Contains(target))
            return Reject(PurchaseError.NotPlanned);

        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        // Stable tie-break: node IDs in ordinal order, independent of packet order.
        foreach (var id in owned.Where(id => graph.Nodes[id].Kind != NodeKind.Unique).Order(StringComparer.Ordinal))
        {
            previous.Add(id, null);
            queue.Enqueue(id);
        }
        while (queue.TryDequeue(out var current))
        {
            if (current == target)
            {
                var path = new List<string>();
                for (string? node = target; node != null && !owned.Contains(node); node = previous[node])
                    path.Add(node);
                path.Reverse();
                return QuotePlanCore(map, owned, path, available);
            }
            foreach (var next in graph.Neighbors[current])
            {
                if (!allowed.Contains(next) || previous.ContainsKey(next) ||
                    graph.Nodes[next].Kind is NodeKind.Transition or NodeKind.Unique && next != target)
                    continue;
                previous.Add(next, current);
                queue.Enqueue(next);
            }
        }
        return Reject(PurchaseError.Disconnected);
    }

    /// <summary>
    /// After local plan removal or a successful partial purchase, retain only the
    /// nodes that can still connect via already-owned and explicitly desired nodes.
    /// Do not introduce any extra nodes. A reachable species transition comes last.
    /// The result is a draft; QuotePlan must validate it again on confirmation.
    /// </summary>
    public static IReadOnlyList<string> RebuildPlan(
        GenomeMap map, IReadOnlySet<string> owned, IEnumerable<string> desired)
    {
        var graph = map.PurchaseGraph;
        if (!graph.IsValidProgress(owned))
            return ImmutableArray<string>.Empty;

        var reachable = new HashSet<string>(owned, StringComparer.Ordinal);
        var remaining = desired.Where(id => id != null && graph.Nodes.ContainsKey(id) &&
            !reachable.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
        var result = new List<string>();
        while (true)
        {
            var next = remaining.FindIndex(id =>
                graph.Nodes[id].Kind is not (NodeKind.Transition or NodeKind.Unique) && graph.IsAdjacent(id, reachable));
            if (next < 0)
                break;
            var id = remaining[next];
            reachable.Add(id);
            result.Add(id);
            remaining.RemoveAt(next);
        }
        var transition = remaining.FirstOrDefault(id =>
            graph.Nodes[id].Kind == NodeKind.Transition && graph.IsAdjacent(id, reachable));
        if (transition != null)
            result.Add(transition);
        return ImmutableArray.CreateRange(result);
    }

    // ordinal includes the node being purchased (the free root makes reachable.Count the ordinal).
    // First 8: 1x. Then quadratic growth; after 16 a cubic premium accelerates deep investment.
    // 100ths of a multiplier kept exact in BigInteger; round once, upwards, to whole mutagen units.
    private static BigInteger ProgressiveCost(NodeKind kind, int ordinal)
    {
        BigInteger x = Math.Max(0, ordinal - NormalPriceNodes);
        BigInteger y = Math.Max(0, ordinal - 16);
        var multiplier100 = 100 + 15*x + 5*x*x + 2*y*y*y;
        return (BaseCost(kind) * multiplier100 + 99) / 100;
    }

    private static BigInteger BaseCost(NodeKind kind) => kind switch
    {
        NodeKind.Minor => 10,
        NodeKind.Major => 30,
        NodeKind.Keystone => 60,
        NodeKind.Transition => 50,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static PurchaseQuote Reject(PurchaseError error) =>
        new(false, error, 0, ImmutableArray<PurchaseStep>.Empty, ImmutableArray<string>.Empty, null);

    internal sealed class Graph
    {
        public readonly IReadOnlyDictionary<string, GenomeNode> Nodes;
        public readonly ImmutableDictionary<string, ImmutableArray<string>> Neighbors;

        public Graph(GenomeMap map)
        {
            Nodes = map.NodesById;
            var edges = Nodes.Keys.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
            foreach (var edge in map.Edges)
            {
                edges[edge.From].Add(edge.To);
                edges[edge.To].Add(edge.From);
            }
            Neighbors = edges.ToImmutableDictionary(kv => kv.Key, kv => kv.Value.Order(StringComparer.Ordinal).ToImmutableArray(), StringComparer.Ordinal);
        }

        public bool IsAdjacent(string id, IReadOnlySet<string> set) =>
            Neighbors[id].Any(set.Contains);

        public bool IsValidProgress(IReadOnlySet<string> owned)
        {
            if (!owned.Contains(Root) || owned.Any(id => !Nodes.TryGetValue(id, out var node) ||
                node.Kind == NodeKind.Transition))
                return false;

            var visited = new HashSet<string>(StringComparer.Ordinal) { Root };
            var queue = new Queue<string>();
            queue.Enqueue(Root);
            while (queue.TryDequeue(out var current))
                foreach (var next in Neighbors[current])
                    if (owned.Contains(next) && Nodes[next].Kind != NodeKind.Unique && visited.Add(next))
                        queue.Enqueue(next);
            return visited.Count == owned.Count(id => Nodes[id].Kind != NodeKind.Unique);
        }
    }
}
