using System.Numerics;
using Content.Client.Light.EntitySystems;
using Content.Shared._Mono.CCVar;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Content.Shared.Light.Components;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Effects;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using DependencyAttribute = Robust.Shared.IoC.DependencyAttribute;

namespace Content.Goobstation.Client.Audio;

public sealed partial class AreaEchoSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private AudioEffectSystem _effects = default!;
    [Dependency] private RoofSystem _roofs = default!;
    [Dependency] private TurfSystem _turf = default!;

    private const float Range = 40f;
    private const float Transition = 0.35f;
    private const int Mask = (int) (CollisionGroup.Opaque | CollisionGroup.Impassable);
    private static readonly Vector2[] Directions =
    [
        Vector2.UnitX, -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY,
        Vector2.Normalize(new(1, 1)), Vector2.Normalize(new(-1, -1)),
        Vector2.Normalize(new(1, -1)), Vector2.Normalize(new(-1, 1)),
    ];

    private bool _enabled;
    private int _directions;
    private int _reflections;
    private float _step;
    private float _interval;
    private float _refresh;
    private float _cooldown;
    private EntityUid? _grid;
    private Vector2 _origin;
    private int _ray;
    private readonly float[] _distances = new float[8];
    private float _paths;
    private float _hits;
    private ReverbProperties _from;
    private ReverbProperties _current;
    private ReverbProperties _target;
    private float _fade;
    private float _nextBlend;

    [ViewVariables] public float RoomGain => _current.Gain;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_config, MonoCVars.AreaEchoEnabled, v => _enabled = v, true);
        Subs.CVar(_config, MonoCVars.AreaEchoHighResolution, v => { _directions = v ? 8 : 4; Invalidate(); }, true);
        Subs.CVar(_config, MonoCVars.AreaEchoReflectionCount, v => { _reflections = Math.Clamp(v, 0, 3); Invalidate(); }, true);
        Subs.CVar(_config, MonoCVars.AreaEchoStepFidelity, v => { _step = float.IsFinite(v) ? Math.Clamp(v, 0.5f, 1f) : 1f; Invalidate(); }, true);
        Subs.CVar(_config, MonoCVars.AreaEchoRecalculationInterval,
            v => { _interval = Math.Max(0.1f, (float) v.TotalSeconds); Invalidate(); }, true);
        SubscribeLocalEvent<DoorComponent, DoorStateChangedEvent>(OnDoor);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnReload);
    }

    private void OnReload(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<AudioPresetPrototype>())
            Invalidate();
    }

    private void OnDoor(EntityUid uid, DoorComponent door, DoorStateChangedEvent args)
    {
        if (_grid != null && Transform(uid).GridUid == _grid &&
            Vector2.DistanceSquared(_transform.GetWorldPosition(uid), _eye.CurrentEye.Position.Position) < Range * Range)
            _refresh = 0;
    }

    private void Invalidate()
    {
        _refresh = 0;
        _ray = 0;
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        var ear = _eye.CurrentEye.Position;
        if (!_enabled || ear.MapId == MapId.Nullspace ||
            !_maps.TryFindGridAt(ear, out var uid, out var grid))
        {
            ResetRoom();
            return;
        }

        _refresh -= frameTime;
        _cooldown -= frameTime;
        var inverse = _transform.GetInvWorldMatrix(uid);
        var local = Vector2.Transform(ear.Position, inverse);
        if (_grid != uid)
        {
            ResetRoom();
            _grid = uid;
        }

        if (_ray != 0 || _cooldown <= 0f && (_refresh <= 0f || Vector2.DistanceSquared(local, _origin) >= 1f))
        {
            var room = new Entity<MapGridComponent, RoofComponent?>(uid, grid, CompOrNull<RoofComponent>(uid));
            if (_ray == 0)
            {
                _origin = local;
                _paths = _hits = 0f;
                _refresh = _interval;
                _cooldown = 0.12f;
            }

            if (!Covered(room, _origin))
            {
                _ray = 0;
                SetTarget(default);
            }
            else
            {
                // Координаты замера остаются на палубе, даже если за эти кадры шаттл развернулся.
                var world = _transform.GetWorldMatrix(uid);
                for (var budget = 0; budget < 2 && _ray < _directions; budget++, _ray++)
                    Trace(room, ear.MapId, world, _ray);

                if (_ray == _directions)
                {
                    _ray = 0;
                    var shape = RoomAcoustics.Measure(_distances[0] + _distances[1], _distances[2] + _distances[3],
                        _paths / _directions, _hits / _directions);
                    SetTarget(shape.Gain > 0 && _prototypes.TryIndex<AudioPresetPrototype>(shape.Preset, out var preset)
                        ? shape.Apply(preset)
                        : default);
                }
            }
        }

        if (_current != _target)
        {
            _fade += frameTime;
            _nextBlend -= frameTime;
            if (_nextBlend <= 0f || _fade >= Transition)
            {
                _current = RoomAcoustics.Blend(_from, _target, _fade / Transition);
                _nextBlend = 0.04f;
            }
        }

        if (_current.Gain <= 0f || !_effects.TryUpdateRoom(_current, out var slot))
        {
            _effects.DetachAll();
            return;
        }

        var sounds = EntityQueryEnumerator<AudioComponent, TransformComponent>();
        while (sounds.MoveNext(out var source, out var audio, out var xform))
        {
            if (!audio.Loaded)
                continue;

            var spatial = !audio.Global && xform.MapID == ear.MapId && xform.GridUid == uid;
            _effects.Route(source, audio, audio.Auxiliary, spatial ? slot : null, audio.LastModifiedTick);
        }
    }

    private void ResetRoom()
    {
        if (_grid == null)
            return;

        _grid = null;
        _cooldown = 0f;
        _current = _target = default;
        Invalidate();
        _effects.DetachAll();
    }

    private void SetTarget(ReverbProperties target)
    {
        if (target.Gain == 0f)
            target = _current with { Gain = 0f };
        if (target == _target)
            return;

        _from = _current.Gain == 0f ? target with { Gain = 0f } : _current;
        _target = target;
        _nextBlend = _fade = 0f;
    }

    private bool Covered(Entity<MapGridComponent, RoofComponent?> room, Vector2 local)
    {
        var index = (local / room.Comp1.TileSize).Floored();
        return _maps.TryGetTileRef(room.Owner, room.Comp1, index, out var tile) && !_turf.IsSpace(tile) &&
               (room.Comp2 == null || _roofs.IsRooved(room!, index));
    }

    private void Trace(Entity<MapGridComponent, RoofComponent?> room, MapId map, Matrix3x2 world, int index)
    {
        var direction = Directions[index];
        var origin = _origin;
        var remaining = Range;
        var ignored = _players.LocalEntity;
        var path = 0f;
        for (var bounce = 0; bounce <= _reflections && remaining > 0.01f; bounce++)
        {
            var ray = new CollisionRay(Vector2.Transform(origin, world), Vector2.TransformNormal(direction, world), Mask);
            // Первым в дереве может попасться объект за стеной. Берём ближайшее пересечение.
            var results = _physics.IntersectRay(map, ray, maxLength: remaining, ignoredEnt: ignored, returnOnFirstHit: false);
            var hit = results.TryFirstOrNull(out var first);
            var distance = hit ? Math.Min(first!.Value.Distance, remaining) : remaining;
            for (var d = _step; d < distance; d += _step)
            {
                if (Covered(room, origin + direction * d))
                    continue;

                distance = d;
                hit = false;
                break;
            }

            if (bounce == 0)
            {
                _distances[index] = distance;
                if (hit)
                    _hits++;
            }

            path += distance;
            remaining -= distance;
            if (!hit || bounce == _reflections)
                break;

            var point = origin + direction * distance;
            direction = Reflect(direction, point / room.Comp1.TileSize);
            origin = point + direction * 0.01f;
            ignored = first!.Value.HitEntity;
        }
        _paths += path;
    }

    internal static Vector2 Reflect(Vector2 direction, Vector2 hit)
    {
        var edge = Vector2.Abs(hit - new Vector2(MathF.Round(hit.X), MathF.Round(hit.Y)));
        if (direction.Y == 0f || direction.X != 0f && edge.X < edge.Y)
            return new Vector2(-direction.X, direction.Y);
        return new Vector2(direction.X, -direction.Y);
    }
}
