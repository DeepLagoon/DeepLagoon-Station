using Robust.Shared.Map;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.Radar;

public sealed partial class RadarBlipSystem
{
    [Dependency] private MetaDataSystem _blipMetadata = default!;
    private readonly Dictionary<MapId, HashSet<EntityUid>> _blipsByMap = new();
    private readonly Dictionary<EntityUid, MapId> _blipMaps = new();
    private static readonly HashSet<EntityUid> EmptyBlips = new();
    private EntityQuery<RadarBlipComponent> _indexedBlips;
    private EntityQuery<TransformComponent> _indexedTransforms;
    private EntityQuery<PhysicsComponent> _indexedPhysics;
    private EntityQuery<MetaDataComponent> _indexedMetadata;
    // Keep an equivalent reference path for controlled local comparisons.
    internal bool IndexBlipsByMap = true;

    private void InitializeBlipIndex()
    {
        _indexedBlips = GetEntityQuery<RadarBlipComponent>();
        _indexedTransforms = GetEntityQuery<TransformComponent>();
        _indexedPhysics = GetEntityQuery<PhysicsComponent>();
        _indexedMetadata = GetEntityQuery<MetaDataComponent>();
        SubscribeLocalEvent<RadarBlipComponent, ComponentStartup>(OnIndexedBlipStartup);
        SubscribeLocalEvent<RadarBlipComponent, ComponentRemove>(OnIndexedBlipRemove);
        SubscribeLocalEvent<RadarBlipComponent, MapUidChangedEvent>(OnIndexedBlipMapChanged);
        SubscribeLocalEvent<RadarBlipComponent, MetaFlagRemoveAttemptEvent>(OnIndexedBlipFlagRemove);
        var existing = AllEntityQuery<RadarBlipComponent, TransformComponent>();
        while (existing.MoveNext(out var uid, out var blip, out var transform))
        {
            if (!blip.Running) continue;
            _blipMetadata.AddFlag(uid, MetaDataFlags.ExtraTransformEvents);
            IndexBlip(uid, transform.MapID);
        }
    }

    private void OnIndexedBlipStartup(Entity<RadarBlipComponent> entity, ref ComponentStartup args)
    {
        _blipMetadata.AddFlag(entity, MetaDataFlags.ExtraTransformEvents);
        IndexBlip(entity, Transform(entity).MapID);
    }

    private void OnIndexedBlipRemove(Entity<RadarBlipComponent> entity, ref ComponentRemove args)
    {
        RemoveIndexedBlip(entity);
        _blipMetadata.RemoveFlag(entity, MetaDataFlags.ExtraTransformEvents);
    }

    private void OnIndexedBlipFlagRemove(Entity<RadarBlipComponent> entity, ref MetaFlagRemoveAttemptEvent args)
    {
        // Other subscribers may also need map/grid events; do not steal their flag.
        if (entity.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ToRemove &= ~MetaDataFlags.ExtraTransformEvents;
    }

    private void OnIndexedBlipMapChanged(Entity<RadarBlipComponent> entity, ref MapUidChangedEvent args)
    {
        if (entity.Comp.Running) IndexBlip(entity, args.Transform.MapID);
        else RemoveIndexedBlip(entity);
    }

    private void IndexBlip(EntityUid uid, MapId map)
    {
        if (_blipMaps.TryGetValue(uid, out var old) && old == map) return;
        RemoveIndexedBlip(uid);
        if (map == MapId.Nullspace) return;
        if (!_blipsByMap.TryGetValue(map, out var entries)) _blipsByMap.Add(map, entries = new());
        entries.Add(uid);
        _blipMaps.Add(uid, map);
    }

    private void RemoveIndexedBlip(EntityUid uid)
    {
        if (!_blipMaps.Remove(uid, out var map) || !_blipsByMap.TryGetValue(map, out var entries)) return;
        entries.Remove(uid);
        if (entries.Count == 0) _blipsByMap.Remove(map);
    }

    private BlipCandidates GetBlipCandidates(MapId map)
    {
        var entries = _blipsByMap.GetValueOrDefault(map) ?? EmptyBlips;
        // A dense single-map world is faster through the engine's contiguous
        // component query. Use the index when it can discard most other maps.
        if (!IndexBlipsByMap || entries.Count > 0 && (long)entries.Count * 4 >= (long)EntityManager.Count<RadarBlipComponent>() * 3)
            return new(EntityQueryEnumerator<RadarBlipComponent, TransformComponent, PhysicsComponent>());
        return new(entries, _indexedBlips, _indexedTransforms, _indexedPhysics, _indexedMetadata);
    }

    // Membership only: every report still reads current components, positions
    // and velocities. This must remain valid across multiple moves in one tick.
    private ref struct BlipCandidates
    {
        private readonly bool _local;
        private HashSet<EntityUid>.Enumerator _entries;
        private EntityQueryEnumerator<RadarBlipComponent, TransformComponent, PhysicsComponent> _global;
        private readonly EntityQuery<RadarBlipComponent> _blips;
        private readonly EntityQuery<TransformComponent> _transforms;
        private readonly EntityQuery<PhysicsComponent> _physics;
        private readonly EntityQuery<MetaDataComponent> _metadata;

        public BlipCandidates(EntityQueryEnumerator<RadarBlipComponent, TransformComponent, PhysicsComponent> global)
        {
            _local = false; _entries = default; _global = global;
            _blips = default; _transforms = default; _physics = default; _metadata = default;
        }

        public BlipCandidates(HashSet<EntityUid> entries, EntityQuery<RadarBlipComponent> blips,
            EntityQuery<TransformComponent> transforms, EntityQuery<PhysicsComponent> physics, EntityQuery<MetaDataComponent> metadata)
        {
            _local = true; _entries = entries.GetEnumerator(); _global = default;
            _blips = blips; _transforms = transforms; _physics = physics; _metadata = metadata;
        }

        public bool MoveNext(out EntityUid uid, out RadarBlipComponent blip, out TransformComponent transform, out PhysicsComponent physics)
        {
            if (!_local) return _global.MoveNext(out uid, out blip!, out transform!, out physics!);
            while (_entries.MoveNext())
            {
                uid = _entries.Current;
                // Match EntityQueryEnumerator, including same-tick pause changes.
                if (_metadata.TryGetComponent(uid, out var metadata) && !metadata.EntityPaused &&
                    _blips.TryGetComponent(uid, out blip!) && _transforms.TryGetComponent(uid, out transform!) &&
                    _physics.TryGetComponent(uid, out physics!)) return true;
            }
            uid = default; blip = null!; transform = null!; physics = null!;
            return false;
        }
    }
}
