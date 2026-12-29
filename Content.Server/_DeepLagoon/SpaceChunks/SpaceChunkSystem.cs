using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.Performance;
using Content.Server._DeepLagoon.SpaceEnvironment;
using Content.Server._NF.Bank;
using Content.Server.Shuttles.Components;
using Content.Server.Station.Systems;
using Content.Server.Worldgen;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Systems.Debris;
using Content.Shared.GameTicking;
using Content.Shared.Mind.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared._DeepLagoon.SpaceEnvironment;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Components;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.SpaceChunks;

/// <summary>
/// Spatial lifetime of closed, stationary space graphs. Active ships, occupied
/// structures and production remain authoritative in ECS. The 128m worldgen
/// cells are indexes, never ownership/deletion boundaries through a hull.
/// </summary>
public sealed partial class SpaceChunkSystem : EntitySystem
{
    // Many iterator steps only move an index or reserve an ID. The wall-clock
    // budget remains authoritative; a small fixed step ceiling must not leave
    // most of that budget unused and stall FTL behind sequential region loads.
    private const int WorkStepLimit = 128;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IDependencyCollection _dependencies = default!;
    [Dependency] private StationSystem _stations = default!;
    [Dependency] private DebrisFeaturePlacerSystem _debris = default!;
    [Dependency] private SharedJointSystem _physicsJoints = default!;
    private readonly Dictionary<EntityUid, Root> _roots = new();
    private readonly Dictionary<(EntityUid Map, Vector2i Cell), HashSet<EntityUid>> _residentCells = new();
    // Keep exactly one scan entry per resident root, even when retirement
    // backpressure prevents the scanner from running for a long time.
    private readonly LinkedList<EntityUid> _scan = new();
    // Keep the full set in travel order. A body reference is only a shortcut for
    // resting cargo. Projectiles and grids always go through the normal queries.
    private readonly Dictionary<EntityUid, PhysicsComponent?> _moving = new();
    private readonly HashSet<EntityUid> _deferredWorldgen = new();
    private readonly Queue<EntityUid> _deferredWorldgenQueue = new();
    private readonly Dictionary<(EntityUid Map, Vector2i Cell), HashSet<Guid>> _coldCells = new();
    private readonly Dictionary<Guid, Region> _cold = new();
    // Detach one world's index in O(1) from EntityDeleted. Visiting every
    // sleeping region here could stall the tick that finishes a large map.
    private readonly Dictionary<EntityUid, HashSet<Guid>> _coldByMap = new();
    private readonly Queue<IEnumerator<Guid>> _deletedWorlds = new();
    // Keep only the original directory and the ids of its detached snapshots.
    // The active data root can change before round cleanup.
    private readonly Dictionary<string, List<Guid>> _detachedFiles = new(StringComparer.Ordinal);
    internal int PendingDeletedWorlds => _deletedWorlds.Count;
    internal int DetachedSnapshotFiles { get; private set; }
    internal long ReleasedRegions { get; private set; }
    private readonly HashSet<EntityUid> _retiring = new();
    private sealed class RetirementBatch(Region region, HashSet<EntityUid> graph)
    {
        public int Remaining = region.RetiringRoots.Length;
        public readonly Region Region = region;
        // Reuse the capture set only while originals exist. A foreign entity
        // must never be treated as part of the durable copy.
        public readonly HashSet<EntityUid> Graph = graph;
        public EntityUid Staging;
        public bool Ready;
    }
    // Account for a large hull even when it is the sole root. Charge the
    // entire snapshot until its last original has actually left ECS.
    private readonly Dictionary<EntityUid, RetirementBatch> _retiringBatches = new();
    private int _retiringEntities;
    public int RetiringEntities => _retiringEntities;
    public int RetiringRoots => _retiring.Count;
    private readonly HashSet<EntityUid> _staging = new();
    // Only completed retirements can enter here. An active load or capture
    // can also have an empty private map between two incremental steps.
    private readonly Queue<EntityUid> _retainedRetirementMaps = new();
    private readonly Queue<IEnumerator<EntityUid>> _garbage = new();
    private Work? _work;
    private Load? _load;
    private TimeSpan _nextObservers, _nextScan;
    private readonly Guid _run = Guid.NewGuid();
    private uint _epoch;
    private sealed class Root(EntityUid map, Vector2i cell, LinkedListNode<EntityUid> scanEntry)
    {
        public EntityUid Map = map;
        public Vector2i Cell = cell;
        public readonly LinkedListNode<EntityUid> ScanEntry = scanEntry;
        public TimeSpan Idle;
        public bool CaptureAlone;
    }
    public bool Enabled { get; private set; }
    private EntityQuery<WorldControllerComponent> _trackedWorlds;
    private EntityQuery<SpaceEnvironmentComponent> _trackedSectors;
    private EntityQuery<Content.Shared.Projectiles.ProjectileComponent> _trackedShots;
    private EntityQuery<MapGridComponent> _trackedGrids;
    private EntityQuery<MapComponent> _trackedMaps;
    private EntityQuery<AudioComponent> _trackedAudio;
    private EntityQuery<WorldChunkComponent> _trackedChunks;
    public int SleepingRegions => _cold.Count;
    public int TrackedRoots => _roots.Count;
    private TimeSpan Budget => TimeSpan.FromMilliseconds(Math.Clamp(_cfg.GetCVar(SpaceChunkCVars.BudgetMs), .1f, 2f));
    public float Lookahead => Enabled ? Math.Clamp(_cfg.GetCVar(SpaceChunkCVars.LookaheadSeconds), 1f, 30f) : 1f;

    public override void Initialize()
    {
        UpdatesBefore.Add(typeof(SharedPhysicsSystem));
        _trackedWorlds = GetEntityQuery<WorldControllerComponent>();
        _trackedSectors = GetEntityQuery<SpaceEnvironmentComponent>();
        _trackedShots = GetEntityQuery<Content.Shared.Projectiles.ProjectileComponent>();
        _trackedGrids = GetEntityQuery<MapGridComponent>();
        _trackedMaps = GetEntityQuery<MapComponent>();
        _trackedAudio = GetEntityQuery<AudioComponent>();
        _trackedChunks = GetEntityQuery<WorldChunkComponent>();
        Enabled = _cfg.GetCVar(SpaceChunkCVars.Enabled);
        _travelBodies = GetEntityQuery<PhysicsComponent>();
        _travelTransforms = GetEntityQuery<TransformComponent>();
        EntityManager.EntityInitialized += OnInitialized;
        EntityManager.EntityDeleted += OnDeleted;
        EntityManager.EntityDirtied += OnChanged;
        SubscribeLocalEvent<TransformComponent, MoveEvent>((Entity<TransformComponent> _, ref MoveEvent args) => OnMoved(ref args));
        // CreateGridEntity initializes/starts components directly and does not
        // raise EntityInitialized. A hull at the origin may never emit a later
        // movement event, so register it explicitly when its grid starts.
        SubscribeLocalEvent<GridStartupEvent>(ev => Track(ev.EntityUid));
        SubscribeLocalEvent<WorldControllerComponent, ComponentStartup>((uid, _, _) => IndexMap(uid));
        SubscribeLocalEvent<SpaceEnvironmentComponent, ComponentStartup>((uid, _, _) => IndexMap(uid));
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Stop());
        Subs.CVar(_cfg, SpaceChunkCVars.Enabled, enabled => { Enabled = enabled; if (enabled) Bootstrap(); else RequestAll(); });
        Bootstrap();
    }

    private bool World(EntityUid map) => (_trackedWorlds.HasComp(map) || _trackedSectors.HasComp(map)) &&
        !_staging.Contains(map) && !TerminatingOrDeleted(map) &&
        _trackedMaps.HasComp(map) && !_trackedGrids.HasComp(map) &&
        !HasComp<Content.Server.Salvage.Expeditions.SalvageExpeditionComponent>(map) &&
        !HasComp<Content.Server._DeepLagoon.Voyages.SectorExpeditionMapComponent>(map);

    public bool RetainWorldgen(EntityUid chunk) => (Enabled || _cold.Count != 0 || _work != null || _load != null) && TryComp<WorldChunkComponent>(chunk, out var world) && World(world.Map);
    public bool ProtectFromWorldgenGc(EntityUid uid) => _retiring.Contains(uid) ||
        Enabled && TryComp<TransformComponent>(uid, out var xform) && xform.MapUid is { } map && World(map);
    public bool IsRetiring(EntityUid uid) => _retiring.Contains(uid);

    // A ship travelling to map coordinates cannot enter Arriving until
    // PrepareArrival restores this exact region. Its frozen original is
    // blocking the flight, it is not the destination. A direct grid target,
    // an uncommitted capture or a live grid never satisfies this check.
    internal bool IsFrozenCopyAt(EntityUid grid, EntityCoordinates target)
    {
        if (!_retiring.Contains(grid) || !MetaData(grid).EntityPaused ||
            Transform(grid).MapUid != target.EntityId || !World(target.EntityId))
            return false;
        var cell = WorldGen.WorldToChunkCoords(target.Position).Floored();
        if (!_coldCells.TryGetValue((target.EntityId, cell), out var regions)) return false;
        foreach (var id in regions)
            if (_cold.TryGetValue(id, out var region) && region.Bounds.Contains(target.Position) &&
                Array.IndexOf(region.RetiringRoots, grid) >= 0)
                return true;
        return false;
    }

    public bool IsStagingMap(EntityUid? uid) => uid is { } map && _staging.Contains(map);

    private void Bootstrap()
    {
        var maps = AllEntityQuery<MapComponent>();
        while (maps.MoveNext(out var uid, out _)) IndexMap(uid);
    }
    private void IndexMap(EntityUid map)
    {
        if (!World(map)) return;
        var children = Transform(map).ChildEnumerator;
        while (children.MoveNext(out var uid)) Track(uid);
    }
    private void OnInitialized(Entity<MetaDataComponent> entity) { OnChanged(entity); Track(entity.Owner); }
    private void OnMoved(ref MoveEvent args)
    {
        // EntityDirtied only fires on the first dirty transition in a tick.
        // Also observe moves so inserting a new item cannot escape a snapshot
        // whose original children have already been validated.
        if (_work is { Watching: true }) OnChanged((args.Sender, args.Entity.Comp2));
        if (!args.ParentChanged && args.Component.ParentUid != args.Component.MapUid &&
            !_trackedShots.HasComp(args.Sender)) return;
        Track(args.Sender, args.Component);
    }
    private void OnDeleted(Entity<MetaDataComponent> entity)
    {
        if (_coldByMap.Count != 0 && _coldByMap.Remove(entity.Owner, out var regions))
            _deletedWorlds.Enqueue(regions.GetEnumerator());
        _staging.Remove(entity.Owner);
        OnChanged(entity); RemoveResidentRoot(entity.Owner); _moving.Remove(entity.Owner); _retiring.Remove(entity.Owner);
        if (_retiringBatches.Remove(entity.Owner, out var batch) && --batch.Remaining == 0)
        {
            _retiringEntities -= batch.Region.Count;
            if (batch.Staging.IsValid() && !TerminatingOrDeleted(batch.Staging))
            {
                if (Transform(batch.Staging).ChildCount == 0)
                {
                    _staging.Remove(batch.Staging);
                    EntityManager.System<StagedMapDeletionSystem>().QueueSpaceStagingMap(batch.Staging);
                }
                else
                {
                    if (batch.Ready)
                        _retainedRetirementMaps.Enqueue(batch.Staging);
                    Log.Warning($"Retained non-empty space retirement map {batch.Staging} for region {batch.Region.Id}.");
                }
            }
        }
    }

    private void RetryRetiredMap()
    {
        if (!_retainedRetirementMaps.TryDequeue(out var uid) || !_staging.Contains(uid) ||
            TerminatingOrDeleted(uid) || !_trackedMaps.TryComp(uid, out var map) ||
            map.MapInitialized || !map.MapPaused || _trackedGrids.HasComp(uid) ||
            !HasComp<Reconstruction.ItemStagingComponent>(uid))
            return;

        // A late child is outside the saved graph. Never retire it with the
        // originals, even if it is only a single loose item.
        if (Transform(uid).ChildCount != 0)
        {
            _retainedRetirementMaps.Enqueue(uid);
            return;
        }

        _staging.Remove(uid);
        EntityManager.System<StagedMapDeletionSystem>().QueueSpaceStagingMap(uid);
    }

    private void Track(EntityUid uid, TransformComponent? xform = null)
    {
        // Read membership on every move, including transitions into and out of a
        // sector. A move event already supplies the current transform.
        if (!Enabled || !_travelTransforms.Resolve(uid, ref xform, false) ||
            xform.MapUid is not { } map || !World(map))
        { RemoveResidentRoot(uid); _moving.Remove(uid); return; }

        if (_trackedShots.HasComp(uid)) { _moving[uid] = null; return; }
        if (xform.ParentUid != map || TerminatingOrDeleted(uid) || _retiring.Contains(uid) ||
            _trackedMaps.HasComp(uid) || _trackedAudio.HasComp(uid) || _trackedChunks.HasComp(uid))
        { RemoveResidentRoot(uid); _moving.Remove(uid); return; }

        var grid = _trackedGrids.HasComp(uid);
        var physical = _travelBodies.TryComp(uid, out var physics);
        if (!grid && !physical && !HasComp<Content.Shared.Item.ItemComponent>(uid))
        { RemoveResidentRoot(uid); _moving.Remove(uid); return; }
        var cell = WorldGen.WorldToChunkCoords(xform.LocalPosition).Floored();
        if (_roots.TryGetValue(uid, out var root))
        {
            if (root.Map != map || root.Cell != cell)
            { RemoveCellMember(uid, root); root.Map = map; root.Cell = cell; root.Idle = _clock.RealTime; AddCellMember(uid, root); }
        }
        else
        {
            var added = new Root(map, cell, _scan.AddLast(uid)) { Idle = _clock.RealTime };
            _roots.Add(uid, added);
            AddCellMember(uid, added);
        }
        if (physics != null && physics.LinearVelocity.LengthSquared() > .0001f)
            _moving[uid] = grid ? null : physics;
        else
            _moving.Remove(uid);
    }

    private void AddCellMember(EntityUid uid, Root root)
    {
        if (!_residentCells.TryGetValue((root.Map, root.Cell), out var members)) _residentCells[(root.Map, root.Cell)] = members = new();
        members.Add(uid);
    }
    private void RemoveCellMember(EntityUid uid, Root root)
    {
        if (!_residentCells.TryGetValue((root.Map, root.Cell), out var members)) return;
        members.Remove(uid); if (members.Count == 0) _residentCells.Remove((root.Map, root.Cell));
    }
    private void RemoveResidentRoot(EntityUid uid)
    {
        if (!_roots.Remove(uid, out var root)) return;
        _scan.Remove(root.ScanEntry);
        RemoveCellMember(uid, root);
    }
    private void OnChanged(Entity<MetaDataComponent> entity)
    {
        if (_work is { Watching: true } work && (work.Graph.Contains(entity.Owner) ||
            TryComp<TransformComponent>(entity, out var xform) &&
            (work.Graph.Contains(xform.ParentUid) || work.Roots.Contains(xform.GridUid ?? entity.Owner)))) work.Changed = true;
    }

    private void ReleaseDeletedWorlds()
    {
        // Only a completed entity deletion is final. A temporarily disabled
        // world, a paused region or a failed load must remain retryable.
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < 16 && _deletedWorlds.TryPeek(out var ids); i++)
        {
            if (!ids.MoveNext())
                _deletedWorlds.Dequeue().Dispose();
            else if (_cold.TryGetValue(ids.Current, out var region))
            {
                // Preserve the normal lifetime of the file. The world no
                // longer exists so no load can ever resolve its external map.
                RememberDetachedFile(region);
                ForgetRegion(region);
                _items.ForgetDeletedWorldSnapshot(region.Id);
                ReleasedRegions++;
            }

            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= .1)
                break;
        }
    }

    public override void Update(float frameTime)
    {
        if (_retainedRetirementMaps.Count != 0)
            RetryRetiredMap();
        if (_deletedWorlds.Count != 0)
            ReleaseDeletedWorlds();
        if (_clock.RealTime >= _nextObservers)
        {
            _nextObservers = _clock.RealTime + TimeSpan.FromMilliseconds(250);
            CollectDemand(); RequestDemandedRegions(); if (!Enabled) RequestAll();
        }
        ProtectTravel(frameTime);
        ResumeWorldgen();
        var wakeStart = Stopwatch.GetTimestamp();
        var wakeBudget = Budget;
        for (var i = 0; i < WorkStepLimit && _wake.TryDequeue(out var uid); i++)
        {
            ReleaseChunkPause(uid);
            if (Stopwatch.GetElapsedTime(wakeStart) >= wakeBudget) return;
        }
        if (_wake.Count > 0) return;
        if (DrainGarbage()) return;
        if (_load != null) { AdvanceLoad(); return; }
        if (_work != null) { AdvanceCapture(); return; }
        if (StartRequestedLoad()) return;
        // Do not create more retirement work while a ship is blocked waiting
        // for an existing snapshot. Finish its dependency chain first.
        // Backpressure applies only to new snapshots. Loading, arrivals and
        // pending retirements above must still progress when this limit is hit.
        if (_waitingForRetirement || _retiring.Count >= 128 || _retiringEntities >= 16384 ||
            EntityManager.System<StagedMapDeletionSystem>().ThrottleSpaceCaptures) return;
        if (!Enabled || _clock.RealTime < _nextScan) return;
        _nextScan = _clock.RealTime + TimeSpan.FromMilliseconds(100);
        var count = Math.Min(32, _scan.Count);
        for (var i = 0; i < count && _scan.First is { } node; i++)
        {
            var uid = node.Value;
            if (TerminatingOrDeleted(uid)) { RemoveResidentRoot(uid); continue; }
            var root = _roots[uid];
            _scan.RemoveFirst();
            _scan.AddLast(node);
            if (!EligibleRoot(uid, root.Map) || Demanded(root.Map, Bounds(uid))) { root.Idle = _clock.RealTime; continue; }
            if (_clock.RealTime - root.Idle < TimeSpan.FromSeconds(Math.Max(10f, _cfg.GetCVar(SpaceChunkCVars.IdleSeconds)))) continue;
            var work = _work = new Work(uid, root.Map) { Bounds = Bounds(uid), LooseMaterialsOnly = IsLooseMaterialStack(uid) };
            work.Steps = Capture(work).GetEnumerator(); break;
        }
    }

    private bool EligibleRoot(EntityUid uid, EntityUid map) => !_retiring.Contains(uid) && CanFreezeRoot(uid, map);

    private bool ProtectedOriginal(EntityUid uid) => HasComp<FTLComponent>(uid) ||
        EntityManager.System<AgeCleanupSystem>().HasShipClaim(uid) ||
        EntityManager.System<AgeCleanupSystem>().IsKeptGrid(uid) || _stations.GetOwningStation(uid) != null;

    private bool CanFreezeRoot(EntityUid uid, EntityUid map) => !TerminatingOrDeleted(uid) && World(map) &&
        (HasComp<MapGridComponent>(uid) || HasComp<PhysicsComponent>(uid) || HasComp<Content.Shared.Item.ItemComponent>(uid)) &&
        Transform(uid).ParentUid == map && !ProtectedOriginal(uid) && !HasComp<CargoProtectionComponent>(uid) &&
        // The abandoned wreck's lifetime runs in ECS. The graph walk calls
        // this for connected roots too, so no neighbour can put it to sleep.
        !EntityManager.System<AgeCleanupSystem>().IsUnclaimedSalvageDrone(uid) &&
        !EntityManager.System<StagedMapDeletionSystem>().IsPending(uid);

    private Box2 Bounds(EntityUid uid) => TryComp<MapGridComponent>(uid, out var grid)
        ? _transform.GetWorldMatrix(uid).TransformBox(grid.LocalAABB).Enlarged(16)
        : Box2.CenteredAround(_transform.GetWorldPosition(uid), new Vector2(32));

    private bool DrainGarbage()
    {
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < 16 && _garbage.TryPeek(out var items); i++)
        {
            if (!items.MoveNext()) { items.Dispose(); _garbage.Dequeue(); continue; }
            EntityManager.System<StagedMapDeletionSystem>().Queue(items.Current);
            if (Stopwatch.GetElapsedTime(started) >= Budget) return true;
        }
        return _garbage.Count != 0;
    }

    private void ReleaseChunkPause(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid) || !MetaData(uid).EntityPaused)
            return;

        // A transfer can replace our temporary pause with the destination map's pause.
        if (Transform(uid).MapUid is { } map && _maps.IsPaused(map))
            return;

        _meta.SetEntityPaused(uid, false);
    }

    private void Stop()
    {
        _epoch++; CancelCapture(); CancelLoad();
        foreach (var uid in _held.Keys.ToArray()) ReleaseChunkPause(uid);
        while (_wake.TryDequeue(out var uid)) ReleaseChunkPause(uid);
        foreach (var region in _cold.Values) DeleteLater(region.File);
        foreach (var (directory, ids) in _detachedFiles)
            DeleteDetachedLater(directory, ids);
        _detachedFiles.Clear();
        DetachedSnapshotFiles = 0;
        while (_deletedWorlds.TryDequeue(out var ids)) ids.Dispose();
        _coldByMap.Clear();
        _cold.Clear(); _coldCells.Clear(); _roots.Clear(); _residentCells.Clear(); _scan.Clear();
        _requested.Clear(); _requestQueue.Clear();
        _urgentRequestQueue.Clear(); _waitingForRetirement = false;
        _retiringBatches.Clear(); _retiringEntities = 0; _staging.Clear();
        _retainedRetirementMaps.Clear();
        _demand.Clear(); _retiring.Clear(); _held.Clear(); _moving.Clear(); _deferredWorldgen.Clear(); _deferredWorldgenQueue.Clear();
        foreach (var garbage in _garbage) garbage.Dispose(); _garbage.Clear();
    }
    public override void Shutdown()
    {
        Stop(); EntityManager.EntityInitialized -= OnInitialized; EntityManager.EntityDeleted -= OnDeleted;
        EntityManager.EntityDirtied -= OnChanged; base.Shutdown();
    }

    public bool DeferWorldgen(EntityUid chunk)
    {
        if (_cold.Count == 0 || !TryComp<WorldChunkComponent>(chunk, out var world)) return false;
        var area = Box2.CenteredAround(WorldGen.ChunkToWorldCoordsCentered(world.Coordinates), new Vector2(WorldGen.ChunkSize));
        if (AreaReady(world.Map, area, allowUnloadedMaterials: false)) return false;
        if (_deferredWorldgen.Add(chunk)) _deferredWorldgenQueue.Enqueue(chunk); return true;
    }
    private void ResumeWorldgen()
    {
        if (_deferredWorldgen.Count == 0) return;
        for (var i = 0; i < 8 && _deferredWorldgenQueue.TryDequeue(out var chunk); i++)
        {
            if (!_deferredWorldgen.Remove(chunk) || TerminatingOrDeleted(chunk) || !HasComp<LoadedChunkComponent>(chunk)) continue;
            if (DeferWorldgen(chunk)) continue;
            _debris.ResumePersistenceWorldgen(chunk); break;
        }
    }
}
