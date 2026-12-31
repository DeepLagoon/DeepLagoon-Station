using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Performance;
using Content.Shared._DeepLagoon.Performance;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server._DeepLagoon.Diagnostics;

public sealed partial class PerformanceMonitorSystem
{
    [Dependency] private SharedPhysicsSystem _worldPhysics = default!;
    [Dependency] private StagedMapDeletionSystem _retirement = default!;
    private Func<int>? _activeContacts;
    private Func<int>? _dormantContacts;
    private Func<EntityUid, (string, string?)> _describeRoot = default!;
    private CensusIndex _worldIds = new();
    private PerformanceWorldCensus? _counting, _previousWorld, _spareWorld;
    private Task<PerformanceWorldSnapshot>? _ranking;
    private PerformanceWorldSnapshot? _world;
    private TimeSpan _nextWorld;
    private int _lastWorldId;
    private long _worldCursor;

    // Server builds pre-dating these counters should display "unavailable". Resolve
    // the two read-only getters once, without hooking the contact processing loop.
    internal static Func<int>? PhysicsCounter(SharedPhysicsSystem physics, string name)
    {
        var property = typeof(SharedPhysicsSystem).GetProperty(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property?.PropertyType == typeof(int) ? property.GetMethod?.CreateDelegate<Func<int>>(physics) : null;
    }

    private void InitializeWorld()
    {
        _activeContacts = PhysicsCounter(_worldPhysics, "ActiveContactCount");
        _dormantContacts = PhysicsCounter(_worldPhysics, "DormantGridContactCount");
        _describeRoot = DescribeRoot;
        EntityManager.EntityAdded += IndexWorld;
        EntityManager.EntityDeleted += UnindexWorld;
        EntityManager.AfterEntityFlush += FlushWorld;
    }

    private void ShutdownWorld()
    {
        EntityManager.EntityAdded -= IndexWorld;
        EntityManager.EntityDeleted -= UnindexWorld;
        EntityManager.AfterEntityFlush -= FlushWorld;
        FlushWorld();
    }

    private void IndexWorld(Entity<MetaDataComponent> entity) => _worldIds.Add(entity.Owner.Id);
    private void UnindexWorld(Entity<MetaDataComponent> entity) => _worldIds.Remove(entity.Owner.Id);

    private void FlushWorld()
    {
        _worldIds = new CensusIndex();
        ResetWorld();
    }

    private void ResetWorld()
    {
        _counting = _previousWorld = _spareWorld = null;
        _ranking = null;
        _world = null;
        _nextWorld = TimeSpan.Zero;
    }

    private (string, string?) DescribeRoot(EntityUid uid)
    {
        if (!uid.IsValid())
            return ("Без привязки", null);
        var name = TryComp<MetaDataComponent>(uid, out var metadata) ? metadata.EntityName : "";
        return ($"#{uid.Id} {name}", _retirement.GetDeferredReason(uid));
    }

    private void UpdateWorld()
    {
        if (_round != CurrentRound)
            return;

        if (_ranking is { } task)
        {
            if (!task.IsCompleted) return;
            _ranking = null;
            if (task.IsCompletedSuccessfully)
            {
                _world = task.GetAwaiter().GetResult();
                if (_journalEnabled)
                    _journal.World(_round, _world);
            }
            else
            {
                Log.Warning($"World census unavailable: {task.Exception?.GetBaseException().GetType().Name}");
                _spareWorld = null;
            }
        }

        if (_counting == null)
        {
            if (_clock.RealTime < _nextWorld)
                return;
            _counting = _spareWorld ?? new PerformanceWorldCensus();
            _spareWorld = null;
            _counting.Started = CleanupTime;
            _counting.AtStart = EntityManager.EntityCount;
            _lastWorldId = _worldIds.LastId;
            _worldCursor = 1;
            _nextWorld = _clock.RealTime + TimeSpan.FromMinutes(1);
        }

        var started = Stopwatch.GetTimestamp();
        var metadata = GetEntityQuery<MetaDataComponent>();
        var transforms = GetEntityQuery<TransformComponent>();
        var bodies = GetEntityQuery<PhysicsComponent>();
        var maps = GetEntityQuery<MapComponent>();
        var grids = GetEntityQuery<MapGridComponent>();
        for (var probes = 0; _worldCursor <= _lastWorldId; probes++)
        {
            if (probes == 4096 || (probes & 31) == 31 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 0.25)
                return;
            var uid = _worldIds.Probe(ref _worldCursor, _lastWorldId);
            if (!uid.IsValid() || !metadata.TryComp(uid, out var meta) || !transforms.TryComp(uid, out var transform))
                continue;
            var physical = bodies.TryComp(uid, out var body);
            // A root may not have its own UID in the transform during initialization.
            var map = transform.MapUid ?? (maps.HasComp(uid) ? uid : EntityUid.Invalid);
            var grid = transform.GridUid ?? (grids.HasComp(uid) ? uid : EntityUid.Invalid);
            _counting.Add(map, grid,
                meta.EntityPrototype?.ID ?? "(без прототипа)", physical, body?.Awake == true,
                body?.ContactCount ?? 0, _describeRoot);
        }

        // Reading the world is confined to the main thread. Rank the completed
        // immutable counts off-thread, then clear the previous scratch buffers.
        // Capture locals so a flush cannot publish or reuse an earlier round's data.
        var completed = _counting;
        completed.AtEnd = EntityManager.EntityCount;
        completed.Finished = CleanupTime;
        var previous = _previousWorld;
        _counting = null;
        _previousWorld = completed;
        _spareWorld = previous;
        _ranking = Task.Run(() =>
        {
            var result = completed.Rank(previous);
            previous?.Clear();
            return result;
        });
    }
}
