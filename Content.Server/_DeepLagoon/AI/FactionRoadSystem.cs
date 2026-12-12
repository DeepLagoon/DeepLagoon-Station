using System.Numerics;
using Content.Shared._DeepLagoon.AI;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.AI;

/// <summary>
/// Builds a light road graph from strategic zone markers and <see cref="FactionRoadWaypointComponent"/>
/// markers. NPC drivers, convoys and buses path along these nodes instead of driving through
/// buildings, and a coarse cache keeps the graph off the hot path.
/// </summary>
public sealed partial class FactionRoadSystem : EntitySystem
{
    [Dependency] private FactionAiConfigSystem _config = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const int MaxNodesPerMap = 96;
    private const int MaxPathNodes = 32;

    private sealed class RoadNode
    {
        public EntityUid Source;
        public Vector2 World;
        public bool BusStop;
        public string? Route;
        public FactionRoadNodeKind Kind;
        public float SpeedLimit;
        public float LinkRange;
        public ProtoId<DLFactionPrototype>? Faction;
    }

    private sealed class RoadGraph
    {
        public readonly List<RoadNode> Nodes = new();
        public readonly List<List<(int Index, float Distance)>> Links = new();
    }

    private readonly Dictionary<MapId, RoadGraph> _graphs = new();
    private TimeSpan _nextRefresh;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        if (now < _nextRefresh)
            return;

        _nextRefresh = now + TimeSpan.FromSeconds(MathF.Max(2f, _config.Config.RoadGraphRefreshSeconds));
        Rebuild();
    }

    private void Rebuild()
    {
        _graphs.Clear();
        var linkRange = MathF.Max(4f, _config.Config.RoadLinkRange);

        var query = EntityQueryEnumerator<FactionWarZoneComponent, FactionWarZoneRuntimeComponent,
            TransformComponent>();
        while (query.MoveNext(out var zoneUid, out var zone, out var runtime, out var xform))
        {
            if (xform.MapID == MapId.Nullspace)
                continue;

            var kind = zone.ZoneType switch
            {
                FactionZoneType.Checkpoint => FactionRoadNodeKind.Checkpoint,
                FactionZoneType.Depot or FactionZoneType.Hideout => FactionRoadNodeKind.Depot,
                _ => FactionRoadNodeKind.BusStop,
            };

            AddNode(xform.MapID, zoneUid, runtime.WorldPosition, busStop: true, kind, 0f, 0f,
                route: null, runtime.Owner);
        }

        var waypoints = EntityQueryEnumerator<FactionRoadWaypointComponent, TransformComponent>();
        while (waypoints.MoveNext(out var waypointUid, out var waypoint, out var xform))
        {
            if (xform.MapID == MapId.Nullspace)
                continue;

            var position = _transform.GetWorldPosition(xform);
            AddNode(xform.MapID, waypointUid, position,
                waypoint.BusStop || waypoint.Kind == FactionRoadNodeKind.BusStop,
                waypoint.Kind, waypoint.SpeedLimit, waypoint.LinkRange, waypoint.Route, null);
        }

        foreach (var (_, graph) in _graphs)
        {
            var count = graph.Nodes.Count;
            for (var i = 0; i < count; i++)
                graph.Links.Add(new List<(int, float)>());

            for (var i = 0; i < count; i++)
            {
                for (var j = i + 1; j < count; j++)
                {
                    var first = graph.Nodes[i];
                    var second = graph.Nodes[j];

                    // Waypoints that belong to different named routes are not linked directly;
                    // junctions without a route connect them.
                    if (first.Route != null && second.Route != null && first.Route != second.Route)
                        continue;

                    var range = MathF.Max(linkRange, MathF.Max(first.LinkRange, second.LinkRange));
                    var distanceSquared = Vector2.DistanceSquared(first.World, second.World);
                    if (distanceSquared > range * range)
                        continue;

                    var distance = MathF.Sqrt(distanceSquared);
                    graph.Links[i].Add((j, distance));
                    graph.Links[j].Add((i, distance));
                }
            }
        }
    }

    private void AddNode(MapId mapId, EntityUid source, Vector2 world, bool busStop,
        FactionRoadNodeKind kind, float speedLimit, float linkRange, string? route,
        ProtoId<DLFactionPrototype>? faction)
    {
        if (!_graphs.TryGetValue(mapId, out var graph))
        {
            graph = new RoadGraph();
            _graphs[mapId] = graph;
        }

        if (graph.Nodes.Count >= MaxNodesPerMap)
            return;

        foreach (var existing in graph.Nodes)
        {
            if (Vector2.DistanceSquared(existing.World, world) < 1f)
                return;
        }

        graph.Nodes.Add(new RoadNode
        {
            Source = source,
            World = world,
            BusStop = busStop,
            Kind = kind,
            SpeedLimit = speedLimit,
            LinkRange = linkRange,
            Route = route,
            Faction = faction,
        });
    }

    /// <summary>
    /// Speed cap of the nearest road node, used by NPC drivers to respect checkpoint and depot
    /// limits. Returns false when the vehicle is not on a mapped road.
    /// </summary>
    public bool TryGetSpeedLimit(MapId mapId, Vector2 point, float fallback, out float limit)
    {
        limit = fallback;
        if (!_graphs.TryGetValue(mapId, out var graph))
            return false;

        var index = NearestNode(graph, point);
        if (index < 0)
            return false;

        var node = graph.Nodes[index];
        if (node.SpeedLimit > 0f)
        {
            limit = node.SpeedLimit;
            return true;
        }

        limit = node.Kind switch
        {
            FactionRoadNodeKind.Checkpoint => MathF.Min(fallback, 3f),
            FactionRoadNodeKind.Depot => MathF.Min(fallback, 2.5f),
            _ => fallback,
        };
        return true;
    }

    /// <summary>
    /// Fills <paramref name="path"/> with world positions to drive through from <paramref name="from"/>
    /// to <paramref name="to"/>. Returns false when no road connection exists and a straight line
    /// fallback was used.
    /// </summary>
    public bool TryBuildPath(MapId mapId, Vector2 from, Vector2 to, List<Vector2> path)
    {
        path.Clear();

        if (!_graphs.TryGetValue(mapId, out var graph) || graph.Nodes.Count < 2)
        {
            path.Add(to);
            return false;
        }

        var start = NearestNode(graph, from);
        var end = NearestNode(graph, to);
        if (start < 0 || end < 0)
        {
            path.Add(to);
            return false;
        }

        var route = FindRoute(graph, start, end);
        if (route == null || route.Count == 0)
        {
            path.Add(to);
            return false;
        }

        // The first node may be behind the vehicle; skip it when the driver already passed it.
        var previous = from;
        var visited = 0;
        foreach (var index in route)
        {
            if (++visited > MaxPathNodes)
                break;

            var world = graph.Nodes[index].World;
            if (Vector2.DistanceSquared(world, previous) < 0.5f)
                continue;

            path.Add(world);
            previous = world;
        }

        if (path.Count == 0 || Vector2.DistanceSquared(path[^1], to) > 1f)
            path.Add(to);

        return true;
    }

    /// <summary>Nearest road node to a point, used to angle checkpoint barriers across the road.</summary>
    public bool TryGetNearestNode(MapId mapId, Vector2 point, out Vector2 node)
    {
        node = default;
        if (!_graphs.TryGetValue(mapId, out var graph) || graph.Nodes.Count == 0)
            return false;

        var index = NearestNode(graph, point);
        if (index < 0)
            return false;

        node = graph.Nodes[index].World;
        return true;
    }

    /// <summary>World positions of friendly or neutral bus stops within <paramref name="radius"/>.</summary>
    public List<Vector2> GetBusStops(MapId mapId, Vector2 around, float radius,
        ProtoId<DLFactionPrototype>? faction)
    {
        var stops = new List<Vector2>();
        if (!_graphs.TryGetValue(mapId, out var graph))
            return stops;

        var squared = MathF.Max(1f, radius) * MathF.Max(1f, radius);
        foreach (var node in graph.Nodes)
        {
            if (!node.BusStop || Vector2.DistanceSquared(node.World, around) > squared)
                continue;

            if (node.Faction != null && node.Faction != faction)
                continue;

            if (stops.Contains(node.World))
                continue;

            stops.Add(node.World);
        }

        return stops;
    }

    private static int NearestNode(RoadGraph graph, Vector2 point)
    {
        var best = -1;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < graph.Nodes.Count; i++)
        {
            var distance = Vector2.DistanceSquared(graph.Nodes[i].World, point);
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            best = i;
        }

        return best;
    }

    private static List<int>? FindRoute(RoadGraph graph, int start, int end)
    {
        if (start == end)
            return new List<int> { end };

        var count = graph.Nodes.Count;
        var distances = new float[count];
        var previous = new int[count];
        var visited = new bool[count];

        for (var i = 0; i < count; i++)
        {
            distances[i] = float.MaxValue;
            previous[i] = -1;
        }

        distances[start] = 0f;

        for (var step = 0; step < count; step++)
        {
            var current = -1;
            var best = float.MaxValue;
            for (var i = 0; i < count; i++)
            {
                if (visited[i] || distances[i] >= best)
                    continue;

                best = distances[i];
                current = i;
            }

            if (current < 0)
                break;

            if (current == end)
                break;

            visited[current] = true;

            foreach (var (neighbour, cost) in graph.Links[current])
            {
                var candidate = distances[current] + cost;
                if (candidate >= distances[neighbour])
                    continue;

                distances[neighbour] = candidate;
                previous[neighbour] = current;
            }
        }

        if (distances[end] >= float.MaxValue)
            return null;

        var route = new List<int>();
        for (var at = end; at >= 0; at = previous[at])
        {
            route.Add(at);
            if (at == start)
                break;
        }

        route.Reverse();
        return route;
    }
}
