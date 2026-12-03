using System.Numerics;
using Robust.Server.Player;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class AdaptiveLoadSystem
{
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    private readonly List<(EntityUid Map, EntityUid? Grid, Vector2 Position, float Range)> _observers = new();
    private readonly HashSet<EntityUid> _eyes = new();
    private readonly Dictionary<EntityUid, bool> _activeGrids = new();
    private uint? _activityTick;
    public int FrozenGridChecks { get; private set; }

    private void ClearActivity()
    {
        _activityTick = null; _observers.Clear(); _eyes.Clear(); _activeGrids.Clear(); FrozenGridChecks = 0;
        DormantBodyChecks = _currentDormantBodyChecks = 0;
    }

    private void RefreshActivity()
    {
        if (_activityTick == _clock.CurTick.Value) return;
        _activityTick = _clock.CurTick.Value;
        _observers.Clear(); _eyes.Clear(); _activeGrids.Clear(); FrozenGridChecks = 0;
        foreach (var session in _players.Sessions)
        {
            if (session.Status != SessionStatus.InGame) continue;
            if (session.AttachedEntity is { } actor) AddObserver(actor);
            foreach (var view in session.ViewSubscriptions) AddObserver(view);
        }
        // Mobile grids keep an approach corridor active before their passengers or
        // collision fixtures reach a suspended area. Read every tick, not once per
        // quality-change interval; arrival does not wait for a background job.
        var grids = EntityQueryEnumerator<MapGridComponent, PhysicsComponent, TransformComponent>();
        while (grids.MoveNext(out var uid, out var grid, out var body, out var xform))
        {
            if (xform.MapUid is not { } map || body.LinearVelocity.LengthSquared() < .01f
                && MathF.Abs(body.AngularVelocity) < .01f) continue;
            var radius = (float)SafeSeconds(_config.GetCVar(AdaptiveLoadCVars.ActiveRadius), 96, 32, 1024);
            var bounds = _transform.GetWorldMatrix(uid).TransformBox(grid.LocalAABB);
            _observers.Add((map, uid, bounds.Center, radius + bounds.Size.Length() / 2 + body.LinearVelocity.Length() * 2));
            _activeGrids[uid] = true;
        }
    }

    private void AddObserver(EntityUid uid)
    {
        if (!_eyes.Add(uid) || !TryComp<TransformComponent>(uid, out var xform) || xform.MapUid is not { } map) return;
        var radius = (float)SafeSeconds(_config.GetCVar(AdaptiveLoadCVars.ActiveRadius), 96, 32, 1024);
        var position = _transform.GetWorldPosition(xform);
        if (TryComp<EyeComponent>(uid, out var eye))
        {
            position += eye.Offset;
            if (eye.Target is { } target && target != uid) AddObserver(target);
        }
        // A whole occupied grid stays active, even when its camera points at a different grid.
        _observers.Add((map, xform.GridUid, position, radius));
    }

    public bool IsDormant(EntityUid uid)
    {
        if (!FreezeInactive || !TryComp<TransformComponent>(uid, out var xform) || xform.MapUid is not { } map) return false;
        RefreshActivity();
        var gridUid = HasComp<MapGridComponent>(uid) ? uid : xform.GridUid;
        if (gridUid is { } grid)
        {
            if (_activeGrids.TryGetValue(grid, out var active)) return !active;
            if (!TryComp<MapGridComponent>(grid, out var gridComp)) return false;
            var bounds = _transform.GetWorldMatrix(grid).TransformBox(gridComp.LocalAABB);
            foreach (var view in _observers)
                if (view.Map == map && (view.Grid == grid || bounds.Enlarged(view.Range).Contains(view.Position)))
                { _activeGrids[grid] = true; return false; }
            _activeGrids[grid] = false; FrozenGridChecks++; return true;
        }
        var position = _transform.GetWorldPosition(xform);
        foreach (var view in _observers)
            if (view.Map == map && Vector2.DistanceSquared(position, view.Position) <= view.Range * view.Range) return false;
        return true;
    }
}
