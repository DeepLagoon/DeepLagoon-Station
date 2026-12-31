using System.Numerics;

namespace Content.Server.Worldgen.Systems.Debris;

/// <summary>Opt-in for the open world. Mission maps and manually placed spawners are independent.</summary>
[RegisterComponent]
public sealed partial class WorldgenDronePopulationComponent : Component;

/// <summary>One snapshot of occupied grids and active hulls. All distances are map-local.</summary>
internal sealed class WorldgenDronePopulation
{
    internal const int GlobalLimit = 25;
    private const int SingleShipLimit = 4;
    private const int GroupLimit = 6;
    internal const float RangeSquared = 2000f * 2000f;
    internal readonly record struct Location(EntityUid Map, Vector2 Center)
    {
        public float DistanceSquared(Location other) => Map == other.Map
            ? Vector2.DistanceSquared(Center, other.Center)
            : float.PositiveInfinity;
    }

    internal readonly record struct Drone(EntityUid Id, EntityUid Ship, float PlayerDistance, float ShipDistance)
    {
        public bool OutOfRange => PlayerDistance > RangeSquared && ShipDistance > RangeSquared;
    }

    internal readonly List<Drone> Drones = new();
    private readonly List<Location> _players = new();
    private readonly Dictionary<EntityUid, Location> _ships = new();
    private readonly HashSet<EntityUid> _group = new();
    private readonly Queue<EntityUid> _search = new();

    internal void Clear()
    {
        _players.Clear();
        _ships.Clear();
        Drones.Clear();
    }

    internal void AddPlayer(Location player) => _players.Add(player);
    internal void AddShip(EntityUid id, Location location) => _ships[id] = location;

    internal void AddDrone(EntityUid id, Location location)
    {
        var playerDistance = float.PositiveInfinity;
        foreach (var player in _players)
            playerDistance = Math.Min(playerDistance, location.DistanceSquared(player));
        var ship = NearestShip(location, out var shipDistance);
        Drones.Add(new Drone(id, ship, playerDistance, shipDistance));
    }

    private EntityUid NearestShip(Location point, out float distance)
    {
        distance = float.PositiveInfinity;
        var best = EntityUid.Invalid;
        foreach (var (uid, ship) in _ships)
        {
            var d = point.DistanceSquared(ship);
            if (d < distance || d == distance && uid.CompareTo(best) < 0)
            {
                distance = d;
                best = uid;
            }
        }
        return best;
    }

    internal bool InRange(Location point)
    {
        NearestShip(point, out var distance);
        return distance <= RangeSquared;
    }

    // Only build the connected component for the group actually requesting a spawn.
    internal bool CanSpawn(Location point)
    {
        if (Drones.Count >= GlobalLimit)
            return false;
        var nearest = NearestShip(point, out var distance);
        if (distance > RangeSquared)
            return false;

        _group.Clear();
        _group.Add(nearest);
        _search.Enqueue(nearest);
        while (_search.TryDequeue(out var current))
        {
            var origin = _ships[current];
            foreach (var (other, ship) in _ships)
                if (origin.DistanceSquared(ship) <= RangeSquared && _group.Add(other))
                    _search.Enqueue(other);
        }

        var remaining = _group.Count == 1 ? SingleShipLimit : GroupLimit;
        foreach (var drone in Drones)
        {
            if (drone.ShipDistance > RangeSquared || !_group.Contains(drone.Ship))
                continue;
            if (--remaining == 0)
                return false;
        }
        return true;
    }
}
