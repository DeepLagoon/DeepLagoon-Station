using System.Linq;
using System.Numerics;
using Content.Shared.Projectiles;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Content.Server.Popups;
using Robust.Shared.Network;

namespace Content.Server._DeepLagoon.SpaceChunks;

public sealed partial class SpaceChunkSystem
{
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private PopupSystem _popups = default!;
    private readonly List<(EntityUid Map, Box2 Bounds)> _demand = new();
    private readonly HashSet<EntityUid> _eyes = new();
    private readonly Dictionary<EntityUid, float> _radarRanges = new();
    private readonly HashSet<Guid> _requested = new();
    private readonly Queue<Guid> _requestQueue = new();
    private readonly Dictionary<EntityUid, (EntityUid Map, Box2 Bounds)> _held = new();
    private readonly HashSet<Guid> _candidates = new();
    private readonly List<EntityUid> _movingFrame = new();

    private void CollectDemand()
    {
        _demand.Clear(); _eyes.Clear(); _radarRanges.Clear();
        var radars = EntityQueryEnumerator<RadarConsoleComponent, TransformComponent>();
        while (radars.MoveNext(out _, out var radar, out var transform))
            if (transform.GridUid is { } grid)
                _radarRanges[grid] = Math.Max(_radarRanges.GetValueOrDefault(grid), radar.MaxRange);
        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is { } actor) DemandEntity(actor);
            foreach (var eye in session.ViewSubscriptions) DemandEntity(eye);
        }
        var jumps = AllEntityQuery<FTLComponent>();
        while (jumps.MoveNext(out var jump))
            if (Exists(jump.TargetCoordinates.EntityId) && _transform.GetMap(jump.TargetCoordinates) is { } map && World(map))
                _demand.Add((map, Box2.CenteredAround(_transform.ToMapCoordinates(jump.TargetCoordinates).Position,
                    new Vector2(Math.Max(256, _cfg.GetCVar(SpaceChunkCVars.WarmRange)) * 2))));
        var shots = EntityQueryEnumerator<ProjectileComponent, TransformComponent>();
        while (shots.MoveNext(out var uid, out _, out _)) DemandEntity(uid);
        foreach (var uid in _moving)
            if (!TerminatingOrDeleted(uid) && TryComp<PhysicsComponent>(uid, out var body) && body.LinearVelocity.LengthSquared() > .0001f) DemandEntity(uid);
    }

    private void DemandEntity(EntityUid uid)
    {
        if (!_eyes.Add(uid) || TerminatingOrDeleted(uid) || !TryComp<TransformComponent>(uid, out var xform) ||
            xform.MapUid is not { } map || !World(map)) return;
        var position = _transform.GetWorldPosition(uid);
        if (TryComp<EyeComponent>(uid, out var eye)) position += eye.Offset;
        var radius = Math.Max(256, _cfg.GetCVar(SpaceChunkCVars.WarmRange));
        if (xform.GridUid is { } grid)
        {
            radius = Math.Max(radius, _radarRanges.GetValueOrDefault(grid, SharedRadarConsoleSystem.DefaultMaxRange));
            if (TryComp<MapGridComponent>(grid, out var hull)) radius += hull.LocalAABB.Size.Length() * .5f;
        }
        var area = Box2.CenteredAround(position, new Vector2(radius * 2));
        var ahead = area.Translated(_physics.GetMapLinearVelocity(uid) * Lookahead);
        _demand.Add((map, Box2.Union(area, ahead)));
    }

    private bool Demanded(EntityUid map, Box2 bounds) => _demand.Any(d => d.Map == map && d.Bounds.Intersects(bounds));
    private static IEnumerable<Vector2i> Cells(Box2 box)
    {
        var min = Content.Server.Worldgen.WorldGen.WorldToChunkCoords(box.BottomLeft).Floored();
        var max = Content.Server.Worldgen.WorldGen.WorldToChunkCoords(box.TopRight).Floored();
        for (var x = min.X; x <= max.X; x++) for (var y = min.Y; y <= max.Y; y++) yield return new(x, y);
    }
    private void FindCold(EntityUid map, Box2 area)
    {
        _candidates.Clear();
        var min = Content.Server.Worldgen.WorldGen.WorldToChunkCoords(area.BottomLeft).Floored();
        var max = Content.Server.Worldgen.WorldGen.WorldToChunkCoords(area.TopRight).Floored();
        var count = ((long)max.X - min.X + 1) * ((long)max.Y - min.Y + 1);
        if (count > _cold.Count)
        {
            foreach (var (id, region) in _cold) if (region.Map == map && region.Bounds.Intersects(area)) _candidates.Add(id);
            return;
        }
        foreach (var cell in Cells(area))
            if (_coldCells.TryGetValue((map, cell), out var regions))
                foreach (var id in regions)
                    if (_cold.TryGetValue(id, out var region) && region.Bounds.Intersects(area)) _candidates.Add(id);
    }
    private void RequestDemandedRegions()
    {
        foreach (var (map, area) in _demand)
        { FindCold(map, area); foreach (var id in _candidates) RequestRegion(id); }
    }
    private void RequestRegion(Guid id) { if (_requested.Add(id)) _requestQueue.Enqueue(id); }
    private void RequestAll() { foreach (var id in _cold.Keys) RequestRegion(id); }

    /// <summary>Used by FTL before leaving hyperspace. A failed disk read never permits arrival into an absent hull.</summary>
    public bool PrepareArrival(EntityCoordinates coordinates, float radius = 256)
    {
        if (_cold.Count == 0 && _work == null && _load == null) return true;
        if (!Exists(coordinates.EntityId) || _transform.GetMap(coordinates) is not { } map || !World(map)) return true;
        return AreaReady(map, Box2.CenteredAround(_transform.ToMapCoordinates(coordinates).Position, new Vector2(radius * 2)));
    }
    private bool AreaReady(EntityUid map, Box2 area)
    {
        FindCold(map, area); foreach (var id in _candidates) RequestRegion(id);
        if (_candidates.Count != 0) return false;
        return _work == null || _work.Map != map || !_work.Bounds.Intersects(area);
    }
    private void ProtectTravel(float frameTime)
    {
        // The large predictive halo normally completes reads long before entry.
        // At the last boundary, wait instead of tunnelling through an unloaded hull.
        _movingFrame.Clear(); _movingFrame.AddRange(_moving);
        foreach (var uid in _movingFrame)
        {
            if (TerminatingOrDeleted(uid) || !TryComp<PhysicsComponent>(uid, out var body) || body.LinearVelocity.LengthSquared() <= .0001f ||
                !TryComp<TransformComponent>(uid, out var xform)) continue;
            if (xform.MapUid is not { } map || !World(map) || _retiring.Contains(uid)) continue;
            var area = Bounds(uid).Enlarged(32);
            area = Box2.Union(area, area.Translated(_physics.GetMapLinearVelocity(uid) * Math.Max(frameTime * 2, .5f)));
            if (AreaReady(map, area)) continue;
            if (!MetaData(uid).EntityPaused)
            {
                _held[uid] = (map, area); _meta.SetEntityPaused(uid, true);
                if (HasComp<Content.Server.Shuttles.Components.ShuttleComponent>(uid) || HasComp<ActorComponent>(uid))
                    _popups.PopupEntity("Загружается область космоса…", uid, Filter.Pvs(uid), true);
            }
        }
        foreach (var (uid, blocked) in _held.ToArray())
        {
            if (TerminatingOrDeleted(uid)) { _held.Remove(uid); continue; }
            var xform = Transform(uid);
            if (xform.MapUid == blocked.Map && !AreaReady(blocked.Map, blocked.Bounds)) continue;
            _held.Remove(uid);
            ReleaseChunkPause(uid);
        }
    }
}
