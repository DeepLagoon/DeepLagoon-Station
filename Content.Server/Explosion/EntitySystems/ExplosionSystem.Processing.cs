using System.Linq;
using System.Numerics;
using Content.Server.Atmos.EntitySystems;
using Content.Server._DeepLagoon.Reconstruction;
using Content.Server.Explosion.Components;
using Content.Shared.Body.Components;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.Database;
using Content.Shared.Explosion;
using Content.Shared.Explosion.Components;
using Content.Shared.Explosion.EntitySystems;
using Content.Shared.Item;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.Tag;
using Content.Shared.Tiles;
using Robust.Server;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

using TimedDespawnComponent = Robust.Shared.Spawners.TimedDespawnComponent;

namespace Content.Server.Explosion.EntitySystems;

public sealed partial class ExplosionSystem
{
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private IBaseServer _baseServer = default!;

    /// <summary>
    ///     Used to limit explosion processing time. See <see cref="MaxProcessingTime"/>.
    /// </summary>
    internal readonly Stopwatch Stopwatch = new();

    /// <summary>
    ///     How many tiles to explode before checking the stopwatch timer
    /// </summary>
    internal static int TileCheckIteration = 1;

    /// <summary>
    ///     Queue for delayed processing of explosions. If there is an explosion that covers more than <see
    ///     cref="TilesPerTick"/> tiles, other explosions will actually be delayed slightly. Unless it's a station
    ///     nuke, this delay should never really be noticeable.
    ///     This is also used to combine explosion intensities of the same kind.
    /// </summary>
    private Queue<QueuedExplosion> _explosionQueue = new();

    /// <summary>
    /// All queued explosions that will be processed in <see cref="_explosionQueue"/>.
    /// These always have the same contents.
    /// </summary>
    private HashSet<QueuedExplosion> _queuedExplosions = new();

    /// <summary>
    ///     The explosion currently being processed.
    /// </summary>
    private Explosion? _activeExplosion;
    private TileGeneration? _tileGeneration;
    private long _nextPreparationReport;
    private int _preparationsSinceReport;
    private int _maxPreparationSlices;
    private double _maxPreparationWallMs;
    private double _maxPreparationSliceMs;
    private double _maxSpawnMs;
    private double _maxDamageSliceMs;

    /// <summary>
    /// This list is used when raising <see cref="BeforeExplodeEvent"/> to avoid allocating a new list per event.
    /// </summary>
    private readonly List<EntityUid> _containedEntities = new();

    private readonly List<(EntityUid, DamageSpecifier)> _toDamage = new();

    // Keep a smaller upper bound than the historical 7 ms default. A single
    // synchronous damage callback or a native split can still overrun a slice.
    internal double SliceMilliseconds => Math.Min(3d, MaxProcessingTime);
    internal long PausedTiles { get; private set; }

    // A work limit in addition to the clock bounds bursts of cheap damage
    // callbacks that enqueue more expensive work for later systems in the tick.
    private const int TargetsPerTick = 128;
    private int _targetsRemaining;
    private long _overBudgetUpdates;
    private long _slowUpdates;
    private long _deferredBodies;
    private GameTick? _lastExplosionTick;
    private double _lastExplosionEndMs;
    private double _remainingSystemsMs;
    private double _tickBudgetMs;
    private bool _normalFirst;

    public void CollectMemoryDiagnostics(Action<string, long> add)
    {
        add("explosion.queued", _explosionQueue.Count);
        add("explosion.micro_queued", _microQueue.Count);
        add("explosion.preparing", _tileGeneration != null ? 1 : 0);
        add("explosion.active", _activeExplosion != null ? 1 : 0);
        add("explosion.retained_targets", (_activeExplosion?.RetainedTargets ?? 0) + _microWork.Targets.Count);
        add("explosion.tracked_entities", (_activeExplosion?.ProcessedEntities.Count ?? 0) + _microProcessed.Count);
        add("explosion.paused_tiles_total", PausedTiles);
        add("explosion.deferred_bodies_total", _deferredBodies);
        add("explosion.over_budget_total", _overBudgetUpdates);
        add("explosion.over_33ms_total", _slowUpdates);
    }

    internal enum TilePhase : byte
    {
        Lookup,
        Damage,
        Anchored,
        Cables,
        Throw,
    }

    // One instance per active blast. Micro-explosions can run between two parts
    // of an ordinary tile and must never overwrite that tile's selected targets.
    internal sealed class TileWork
    {
        public readonly List<EntityUid> Targets = new();
        public readonly List<EntityUid> Anchored = new();
        public readonly List<EntityUid> Cables = new();
        public TilePhase Phase;
        public bool InSpace;
        public bool Blocked;
        public int Next;

        public void Advance(TilePhase phase)
        {
            Phase = phase;
            Next = 0;
        }

        public void Clear()
        {
            Advance(TilePhase.Lookup);
            InSpace = false;
            Blocked = false;
            Targets.Clear();
            Anchored.Clear();
            Cables.Clear();
        }
    }

    private bool PauseTile(double deadline, bool target = false)
    {
        if (Stopwatch.Elapsed.TotalMilliseconds >= deadline || target && _targetsRemaining <= 0)
        {
            PausedTiles++;
            return true;
        }

        if (target)
            _targetsRemaining--;
        return false;
    }

    private const int ItemThrowsPerTick = 64;
    private int _remainingItemThrowsThisTick;

    private void OnMapRemoved(MapRemovedEvent ev)
    {
        // If a map was deleted, check the explosion currently being processed belongs to that map.
        if (_tileGeneration?.Position.MapId == ev.MapId) { _tileGeneration.Steps.Dispose(); _tileGeneration = null; }
        if (_activeExplosion?.Epicenter.MapId != ev.MapId)
            return;

        QueueDel(_activeExplosion.VisualEnt);
        _activeExplosion.Dispose();
        _activeExplosion = null;
        _nodeGroupSystem.PauseUpdating = false;
        _pathfindingSystem.PauseUpdating = false;
    }

    /// <summary>
    ///     Process the explosion queue.
    /// </summary>
    public override void Update(float frameTime)
    {
        if (_activeExplosion == null && _tileGeneration == null && _explosionQueue.Count == 0 && _microQueue.Count == 0)
            // nothing to do
            return;

        // The current tick has not reached post-engine work and PVS yet. Reserve
        // what they and the remaining systems used after our last update. Never
        // reuse a sample from an earlier blast after an idle tick.
        var tick = _gameTiming.CurTick;
        _tickBudgetMs = _gameTiming.TickPeriod.TotalMilliseconds;
        _remainingSystemsMs = EstimateRemainingSystems(tick, _lastExplosionTick,
            _baseServer.PreviousTickDuration.TotalMilliseconds, _lastExplosionEndMs);
        Stopwatch.Restart();
        ProcessQueue();
        var elapsed = Stopwatch.Elapsed.TotalMilliseconds;
        _lastExplosionTick = tick;
        _lastExplosionEndMs = _baseServer.CurrentTickElapsed.TotalMilliseconds;
        if (elapsed > SliceMilliseconds)
            _overBudgetUpdates++;
        if (elapsed > 1000d / 30)
            _slowUpdates++;
    }

    internal static double EstimateRemainingSystems(GameTick tick, GameTick? lastTick,
        double previousDurationMs, double lastEndMs)
        => lastTick is { } last && last + 1u == tick && lastEndMs > 0
            ? Math.Max(0, previousDurationMs - lastEndMs)
            : 0;

    internal static bool ShouldDeferBody(double previousCostMs, double sliceElapsedMs,
        double sliceMs, double tickElapsedMs, double remainingSystemsMs, double tickBudgetMs)
    {
        // Before the first measured body, and for inexpensive work, use the
        // ordinary queue limits. PauseTile handles slices that are already up.
        if (previousCostMs < 0.6 || sliceElapsedMs >= sliceMs || sliceElapsedMs + previousCostMs <= sliceMs)
            return false;

        return sliceMs <= 1 ||
               tickBudgetMs > 0 && tickElapsedMs > 0 &&
               tickElapsedMs + previousCostMs + remainingSystemsMs > tickBudgetMs;
    }

    private double PreparationDeadline => Math.Max(SliceMilliseconds - 1, 0.1);

    private void ProcessQueue()
    {
        _measureConsequences = _cfg.IsCVarRegistered("log.perf_diagnostics") && _cfg.GetCVar<int>("log.perf_diagnostics") > 0;
        _remainingItemThrowsThisTick = ItemThrowsPerTick;
        // A synchronous damage callback can exceed its slice. Reserve the next
        // tick for normal blasts if there was no time left to start one.
        if (!_normalFirst || (_activeExplosion == null && _tileGeneration == null && _explosionQueue.Count == 0))
        {
            _targetsRemaining = TargetsPerTick / 2;
            ProcessMicroExplosions();
            _normalFirst = Stopwatch.Elapsed.TotalMilliseconds >= PreparationDeadline;
        }
        else
            _normalFirst = false;

        _targetsRemaining = TargetsPerTick;

        var tilesRemaining = TilesPerTick;
        while (tilesRemaining > 0 && SliceMilliseconds > Stopwatch.Elapsed.TotalMilliseconds)
        {
            // if there is no active explosion, get a new one to process
            if (_activeExplosion == null)
            {
                // EXPLOSION TODO allow explosion spawning to be interrupted by time limit. In the meantime, ensure that
                // there is at-least 1ms of time left before creating a new explosion
                if (PreparationDeadline < Stopwatch.Elapsed.TotalMilliseconds)
                    break;

                if (_tileGeneration == null)
                {
                    if (!_explosionQueue.TryDequeue(out var queued)) break;
                    _queuedExplosions.Remove(queued);
                    if (TerminatingOrDeleted(queued.Epicenter.EntityId)) continue;
                    var position = _transformSystem.ToMapCoordinates(queued.Epicenter);
                    if (!_map.MapExists(position.MapId)) continue;
                    var source = Transform(queued.Epicenter.EntityId).GridUid ?? queued.Epicenter.EntityId;
                    if (TryComp<ProtectedGridComponent>(source, out var protectedGrid) && protectedGrid.PreventExplosions) continue;
                    _tileGeneration = new TileGeneration { Queued = queued, Position = position, Started = System.Diagnostics.Stopwatch.GetTimestamp() };
                    _tileGeneration.Steps = GenerateExplosionTiles(position, queued.Proto.ID, queued.TotalIntensity,
                        queued.Slope, queued.MaxTileIntensity, _tileGeneration).GetEnumerator();
                }
                var generation = _tileGeneration;
                generation.Slices++;
                var ready = false;
                var preparationStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    while (Stopwatch.Elapsed.TotalMilliseconds < SliceMilliseconds)
                    {
                        if (generation.Steps.MoveNext()) continue;
                        ready = true; break;
                    }
                }
                catch
                {
                    generation.Steps.Dispose(); _tileGeneration = null;
                    throw;
                }
                _maxPreparationSliceMs = Math.Max(_maxPreparationSliceMs,
                    System.Diagnostics.Stopwatch.GetElapsedTime(preparationStarted).TotalMilliseconds);
                if (!ready) break;
                generation.Steps.Dispose(); _tileGeneration = null;
                var spawnStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                _activeExplosion = SpawnExplosion(generation.Queued, generation);
                _maxSpawnMs = Math.Max(_maxSpawnMs, System.Diagnostics.Stopwatch.GetElapsedTime(spawnStarted).TotalMilliseconds);
                _preparationsSinceReport++;
                _maxPreparationSlices = Math.Max(_maxPreparationSlices, generation.Slices);
                _maxPreparationWallMs = Math.Max(_maxPreparationWallMs, System.Diagnostics.Stopwatch.GetElapsedTime(generation.Started).TotalMilliseconds);
                var reportAt = System.Diagnostics.Stopwatch.GetTimestamp();
                if (reportAt >= _nextPreparationReport && _cfg.IsCVarRegistered("log.perf_diagnostics") && _cfg.GetCVar<int>("log.perf_diagnostics") > 0)
                {
                    Log.Info($"Explosion preparation summary: count={_preparationsSinceReport} max_slices={_maxPreparationSlices} max_wall_ms={_maxPreparationWallMs:F1} max_prepare_slice_ms={_maxPreparationSliceMs:F2} max_spawn_ms={_maxSpawnMs:F2} max_damage_slice_ms={_maxDamageSliceMs:F2}");
                    _preparationsSinceReport = _maxPreparationSlices = 0; _maxPreparationWallMs = 0;
                    _maxPreparationSliceMs = _maxSpawnMs = _maxDamageSliceMs = 0;
                    _nextPreparationReport = reportAt + 30 * System.Diagnostics.Stopwatch.Frequency;
                }

                // explosion spawning can be null if something somewhere went wrong. (e.g., negative explosion
                // intensity).
                if (_activeExplosion == null)
                    continue;

                // just a lil nap
                if (SleepNodeSys)
                {
                    _nodeGroupSystem.PauseUpdating = true;
                    _pathfindingSystem.PauseUpdating = true;
                    // snooze grid-chunk regeneration?
                    // snooze power network (recipients look for new suppliers as wires get destroyed).
                }

                if (_activeExplosion.Area > SingleTickAreaLimit)
                    break; // start processing next turn.
            }

            // TODO EXPLOSION  check if active explosion is on a paused map. If it is... I guess support swapping out &
            // storing the "currently active" explosion?

#if EXCEPTION_TOLERANCE
            try
            {
#endif
            var damageStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var processed = _activeExplosion.Process(tilesRemaining);
            _maxDamageSliceMs = Math.Max(_maxDamageSliceMs,
                System.Diagnostics.Stopwatch.GetElapsedTime(damageStarted).TotalMilliseconds);
            ReportConsequences();
            tilesRemaining -= processed;

            // has the explosion finished processing?
            if (_activeExplosion == null)
                break;
            if (_activeExplosion.FinishedProcessing)
            {
                var comp = EnsureComp<TimedDespawnComponent>(_activeExplosion.VisualEnt);
                comp.Lifetime = _cfg.GetCVar(CCVars.ExplosionPersistence);
                _appearance.SetData(_activeExplosion.VisualEnt, ExplosionAppearanceData.Progress, int.MaxValue);
                _activeExplosion.Dispose();
                _activeExplosion = null;
            }
            else if (processed == 0 || _targetsRemaining == 0)
                break;
#if EXCEPTION_TOLERANCE
            }
            catch (Exception e)
            {
                // Ensure the system does not get stuck in an error-loop.
                if (_activeExplosion != null)
                {
                    QueueDel(_activeExplosion.VisualEnt);
                    _activeExplosion.Dispose();
                }
                _activeExplosion = null;
                _nodeGroupSystem.PauseUpdating = false;
                _pathfindingSystem.PauseUpdating = false;
                throw;
            }
#endif
        }

        if (Log.IsLogLevelEnabled(LogLevel.Debug))
            Log.Debug($"Processed {TilesPerTick - tilesRemaining} tiles in {Stopwatch.Elapsed.TotalMilliseconds}ms");

        // we have finished processing our tiles. Is there still an ongoing explosion?
        if (_activeExplosion != null)
        {
            _appearance.SetData(_activeExplosion.VisualEnt, ExplosionAppearanceData.Progress, _activeExplosion.CurrentIteration + 1);
            return;
        }

        if (_explosionQueue.Count > 0)
            return;

        //wakey wakey
        _nodeGroupSystem.PauseUpdating = false;
        _pathfindingSystem.PauseUpdating = false;
    }

    /// <summary>
    ///     Determines whether an entity is blocking a tile or not. (whether it can prevent the tile from being uprooted
    ///     by an explosion).
    /// </summary>
    /// <remarks>
    ///     Used for a variation of <see cref="TurfHelpers.IsBlockedTurf()"/> that makes use of the fact that we have
    ///     already done an entity lookup on a tile, and don't need to do so again.
    /// </remarks>
    public bool IsBlockingTurf(EntityUid uid)
    {
        if (EntityManager.IsQueuedForDeletion(uid))
            return false;

        if (!_physicsQuery.TryGetComponent(uid, out var physics))
            return false;

        return physics.CanCollide && physics.Hard && (physics.CollisionLayer & (int) CollisionGroup.Impassable) != 0;
    }

    /// <summary>
    ///     Find entities on a grid tile using the EntityLookupComponent and apply explosion effects.
    /// </summary>
    /// <returns>Null while suspended, otherwise whether the floor can be uprooted.</returns>
    internal bool? ExplodeTile(TileWork work, double deadline, BroadphaseComponent lookup,
        Entity<MapGridComponent> grid,
        Vector2i tile,
        float throwForce,
        DamageSpecifier damage,
        MapCoordinates epicenter,
        HashSet<EntityUid> processed,
        string id,
        float? fireStacks,
        float? temperature,
        float currentIntensity,
        EntityUid? cause,
        in CombatTraceSystem.Blast trace,
        ref int remainingItemThrows)
    {
        var size = grid.Comp.TileSize;
        var gridBox = new Box2(tile * size, (tile + 1) * size);

        // Retain only IDs across updates. A component may be deleted or
        // replaced between selection and the next tick.
        var state = (work.Targets, processed);
        if (work.Phase == TilePhase.Lookup)
        {
            using (MeasureConsequence(ConsequencePhase.EntityLookup, grid.Owner))
            {
                lookup.DynamicTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
                lookup.StaticTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
                lookup.SundriesTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
                lookup.StaticSundriesTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
            }
            work.Advance(TilePhase.Damage);
        }

        if (work.Phase == TilePhase.Damage)
        {
            if (!DrainTargets(work, deadline, epicenter, damage, throwForce, id, fireStacks, cause, trace, ref remainingItemThrows))
                return null;

            using (MeasureConsequence(ConsequencePhase.EntityLookup, grid.Owner))
                _map.GetAnchoredEntities(grid, tile, work.Anchored);
            work.Advance(TilePhase.Anchored);
        }

        if (work.Phase == TilePhase.Anchored)
        {
            while (work.Next < work.Anchored.Count)
            {
                if (PauseTile(deadline, target: true))
                    return null;
                var entity = work.Anchored[work.Next++];
                if (!StillAnchored(entity, grid.Owner))
                    continue;

                processed.Add(entity);
                if (_subFloorQuery.HasComponent(entity))
                    work.Cables.Add(entity);
                else
                    ProcessEntity(entity, epicenter, damage, throwForce, id, null, fireStacks, cause, trace, ref remainingItemThrows);
            }

            if (PauseTile(deadline))
                return null;
            if (temperature != null)
            {
                using var measurement = MeasureConsequence(ConsequencePhase.AtmosphereAndFire, grid.Owner);
                _atmosphere.HotspotExpose(grid.Owner, tile, temperature.Value, currentIntensity, cause, true);
            }

            // Destroyed walls can spawn girders. Check the resulting blockers
            // before igniting the tile or damaging cables under the floor.
            if (work.Anchored.Count > 0)
            {
                work.Anchored.Clear();
                using (MeasureConsequence(ConsequencePhase.EntityLookup, grid.Owner))
                    _map.GetAnchoredEntities(grid, tile, work.Anchored);
                foreach (var entity in work.Anchored)
                    work.Blocked |= IsBlockingTurf(entity);
            }

            if (!work.Blocked)
            {
                using var measurement = MeasureConsequence(ConsequencePhase.AtmosphereAndFire, grid.Owner);
                var explosionType = _prototypeManager.Index<ExplosionPrototype>(id);
                if (_robustRandom.Prob(explosionType.FireChance))
                    _tileFire.TryDoTileFire(_map.ToCoordinates(grid, tile, grid),
                        stage: _robustRandom.Next(explosionType.MinFireLevel, explosionType.MaxFireLevel + 1));
            }
            work.Advance(TilePhase.Cables);
        }

        if (work.Phase == TilePhase.Cables)
        {
            while (!work.Blocked && work.Next < work.Cables.Count)
            {
                if (PauseTile(deadline, target: true))
                    return null;
                var entity = work.Cables[work.Next++];
                if (StillAnchored(entity, grid.Owner))
                    ProcessEntity(entity, epicenter, damage, throwForce, id, null, fireStacks, cause, trace, ref remainingItemThrows);
            }

            if (throwForce <= 0)
                return !work.Blocked;

            // Newly spawned debris gets an impulse, never a second damage pass.
            using (MeasureConsequence(ConsequencePhase.EntityLookup, grid.Owner))
            {
                lookup.DynamicTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
                lookup.SundriesTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
            }
            work.Advance(TilePhase.Throw);
        }

        if (!DrainTargets(work, deadline, epicenter, null, throwForce, id, null, cause, trace, ref remainingItemThrows))
            return null;
        return !work.Blocked;
    }

    private bool StillAnchored(EntityUid entity, EntityUid grid) =>
        !TerminatingOrDeleted(entity) && TryComp(entity, out TransformComponent? xform) &&
        xform.Anchored && xform.GridUid == grid;

    private bool DrainTargets(TileWork work, double deadline, MapCoordinates epicenter, DamageSpecifier? damage,
        float throwForce, string id, float? fireStacks, EntityUid? cause, in CombatTraceSystem.Blast trace,
        ref int remainingItemThrows)
    {
        double lastBodyCost = 0;
        while (work.Next < work.Targets.Count)
        {
            var uid = work.Targets[work.Next];
            var body = damage != null && HasComp<BodyComponent>(uid);
            var start = body ? Stopwatch.Elapsed.TotalMilliseconds : 0;
            // Leave this target and its quota untouched. Reset the estimate
            // on resumption so even an overloaded tick can make progress.
            if (body && lastBodyCost > 0 && _targetsRemaining > 0 &&
                ShouldDeferBody(lastBodyCost, start, deadline, _baseServer.CurrentTickElapsed.TotalMilliseconds,
                    _remainingSystemsMs, _tickBudgetMs))
            {
                _deferredBodies++;
                PausedTiles++;
                return false;
            }

            if (PauseTile(deadline, target: true))
                return false;

            work.Next++;
            if (!EntityManager.TransformQuery.TryGetComponent(uid, out var transform) ||
                transform.MapID != epicenter.MapId || TerminatingOrDeleted(uid) ||
                transform.GridUid is { } grid && TryComp<ProtectedGridComponent>(grid, out var protection) &&
                protection.PreventExplosions)
                continue;

            // Finish one target and its contents atomically. Do not retain the
            // nested damage worklist or a live ECS enumerator across ticks.
            ProcessEntity(uid, epicenter, damage, throwForce, id, transform, fireStacks, cause, trace, ref remainingItemThrows);
            if (body)
                lastBodyCost = Stopwatch.Elapsed.TotalMilliseconds - start;
        }
        work.Targets.Clear();
        return true;
    }

    private static bool GridQueryCallback(
        ref (List<EntityUid> List, HashSet<EntityUid> Processed) state,
        in EntityUid uid)
    {
        if (state.Processed.Add(uid))
            state.List.Add(uid);

        return true;
    }

    private static bool GridQueryCallback(
        ref (List<EntityUid> List, HashSet<EntityUid> Processed) state,
        in FixtureProxy proxy)
    {
        var owner = proxy.Entity;
        return GridQueryCallback(ref state, in owner);
    }

    /// <summary>
    ///     Same as <see cref="ExplodeTile"/>, but for SPAAAAAAACE.
    /// </summary>
    internal bool ExplodeSpace(TileWork work, Entity<BroadphaseComponent> lookup,
        Matrix3x2 spaceMatrix,
        Matrix3x2 invSpaceMatrix,
        Vector2i tile,
        float throwForce,
        DamageSpecifier damage,
        MapCoordinates epicenter,
        HashSet<EntityUid> processed,
        string id,
        float? fireStacks,
        EntityUid? cause,
        in CombatTraceSystem.Blast trace,
        ref int remainingItemThrows)
    {
        var gridBox = Box2.FromDimensions(tile * DefaultTileSize, new Vector2(DefaultTileSize, DefaultTileSize));
        var worldBox = spaceMatrix.TransformBox(gridBox);
        var state = (work.Targets, processed, invSpaceMatrix, lookup.Owner, EntityManager.TransformQuery, gridBox, _transformSystem);
        if (work.Phase == TilePhase.Lookup)
        {
            work.InSpace = true;
            using (MeasureConsequence(ConsequencePhase.EntityLookup, lookup.Owner))
            {
                lookup.Comp.DynamicTree.QueryAabb(ref state, SpaceQueryCallback, worldBox, true);
                lookup.Comp.StaticTree.QueryAabb(ref state, SpaceQueryCallback, worldBox, true);
                lookup.Comp.SundriesTree.QueryAabb(ref state, SpaceQueryCallback, worldBox, true);
                lookup.Comp.StaticSundriesTree.QueryAabb(ref state, SpaceQueryCallback, worldBox, true);
            }
            work.Advance(TilePhase.Damage);
        }

        if (work.Phase == TilePhase.Damage)
        {
            if (!DrainTargets(work, SliceMilliseconds, epicenter, damage, throwForce, id, fireStacks, cause, trace, ref remainingItemThrows))
                return false;
            if (throwForce <= 0)
                return true;

            using (MeasureConsequence(ConsequencePhase.EntityLookup, lookup.Owner))
            {
                lookup.Comp.DynamicTree.QueryAabb(ref state, SpaceQueryCallback, worldBox, true);
                lookup.Comp.SundriesTree.QueryAabb(ref state, SpaceQueryCallback, worldBox, true);
            }
            work.Advance(TilePhase.Throw);
        }

        return DrainTargets(work, SliceMilliseconds, epicenter, null, throwForce, id, fireStacks, cause, trace, ref remainingItemThrows);
    }

    private static bool SpaceQueryCallback(
        ref (List<EntityUid> List, HashSet<EntityUid> Processed, Matrix3x2 InvSpaceMatrix, EntityUid LookupOwner, EntityQuery<TransformComponent> XformQuery, Box2 GridBox, SharedTransformSystem System) state,
        in EntityUid uid)
    {
        if (state.Processed.Contains(uid))
            return true;

        var xform = state.XformQuery.GetComponent(uid);

        var wpos = xform.ParentUid == state.LookupOwner ? xform.LocalPosition : state.System.GetWorldPosition(xform);
        if (state.GridBox.Contains(Vector2.Transform(wpos, state.InvSpaceMatrix)))
        {
            state.Processed.Add(uid);
            state.List.Add(uid);
        }

        return true;
    }

    private static bool SpaceQueryCallback(
        ref (List<EntityUid> List, HashSet<EntityUid> Processed, Matrix3x2 InvSpaceMatrix, EntityUid LookupOwner, EntityQuery<TransformComponent> XformQuery, Box2 GridBox, SharedTransformSystem System) state,
        in FixtureProxy proxy)
    {
        var uid = proxy.Entity;
        return SpaceQueryCallback(ref state, in uid);
    }

    private DamageSpecifier GetDamage(EntityUid uid,
        string id, DamageSpecifier damage)
    {
        // TODO Explosion Performance
        // Cache this? I.e., instead of raising an event, check for a component?
        var resistanceEv = new GetExplosionResistanceEvent(id);
        RaiseLocalEvent(uid, ref resistanceEv);
        resistanceEv.DamageCoefficient = Math.Max(0, resistanceEv.DamageCoefficient);

        // ReSharper disable once CompareOfFloatsByEqualityOperator
        if (resistanceEv.DamageCoefficient != 1)
            damage *= resistanceEv.DamageCoefficient;

        return damage;
    }

    private void GetEntitiesToDamage(EntityUid uid, DamageSpecifier originalDamage, string prototype)
    {
        _toDamage.Clear();

        // don't raise BeforeExplodeEvent if the entity is completely immune to explosions
        var thisDamage = GetDamage(uid, prototype, originalDamage);
        if (thisDamage.Empty)
            return;

        _toDamage.Add((uid, thisDamage));

        for (var i = 0; i < _toDamage.Count; i++)
        {
            var (ent, damage) = _toDamage[i];
            _containedEntities.Clear();
            var ev = new BeforeExplodeEvent(damage, prototype, _containedEntities);
            RaiseLocalEvent(ent, ref ev);

            if (_containedEntities.Count == 0)
                continue;

            // ReSharper disable once CompareOfFloatsByEqualityOperator
            if (ev.DamageCoefficient != 1)
                damage *= ev.DamageCoefficient;

            _toDamage.EnsureCapacity(_toDamage.Count + _containedEntities.Count);
            foreach (var contained in _containedEntities)
            {
                var newDamage = GetDamage(contained, prototype, damage);
                _toDamage.Add((contained, newDamage));
            }
        }
    }

    /// <summary>
    ///     This function actually applies the explosion affects to an entity.
    /// </summary>
    private void ProcessEntity(
        EntityUid uid,
        MapCoordinates epicenter,
        DamageSpecifier? originalDamage,
        float throwForce,
        string id,
        TransformComponent? xform,
        float? fireStacksOnIgnite,
        EntityUid? cause,
        in CombatTraceSystem.Blast trace,
        ref int remainingItemThrows)
    {
        if (originalDamage != null)
        {
            using (MeasureConsequence(ConsequencePhase.ResistanceAndContents, uid))
                GetEntitiesToDamage(uid, originalDamage, id);
            foreach (var (entity, damage) in _toDamage)
            {
                if (_actorQuery.HasComp(entity))
                {
                    // Log damage to player entities only, cause this will create a massive amount of log spam otherwise.
                    if (cause != null)
                    {
                        _adminLogger.Add(LogType.ExplosionHit, LogImpact.Medium, $"Explosion of {ToPrettyString(cause):actor} dealt {damage.GetTotal()} damage to {ToPrettyString(entity):subject}");
                    }
                    else
                    {
                        _adminLogger.Add(LogType.ExplosionHit, LogImpact.Medium, $"Explosion at {epicenter:epicenter} dealt {damage.GetTotal()} damage to {ToPrettyString(entity):subject}");
                    }

                }

                // TODO EXPLOSIONS turn explosions into entities, and pass the the entity in as the damage origin.
                using var measurement = MeasureConsequence(ConsequencePhase.Damage, entity);
                using var source = _combatTrace.DamageFrom(trace);
                var applied = _damageableSystem.TryChangeDamage(entity, damage, ignoreResistances: true, ignoreGlobalModifiers: true,
                // Mono: Explosion flag for plate protection
                originFlag: DamageableSystem.DamageOriginFlag.Explosion);
                if (trace.Id != 0 && applied != null)
                    _combatTrace.BlastEffect(trace, cause, entity, epicenter, (float) applied.GetTotal(), "урон");

            }
            _toDamage.Clear();
            _containedEntities.Clear();
        }

        // ignite entities with the flammable component
        using var igniteAndThrow = MeasureConsequence(ConsequencePhase.IgniteAndThrow, uid);
        if (fireStacksOnIgnite != null)
        {
            if (_flammableQuery.TryGetComponent(uid, out var flammable))
            {
                flammable.FireStacks += fireStacksOnIgnite.Value;
                _flammableSystem.Ignite(uid, uid, flammable);
                _combatTrace.BlastEffect(trace, cause, uid, epicenter, fireStacksOnIgnite.Value, "огненные стаки");
            }
        }

        // throw
        if (xform != null // null implies anchored or in a container
            && !xform.Anchored
            && throwForce > 0
            && !EntityManager.IsQueuedForDeletion(uid)
            && _physicsQuery.TryGetComponent(uid, out var physics)
            && physics.BodyType == BodyType.Dynamic)
        {
            // Keep damage and ignition for every entity, but limit how much loose cargo is
            // turned into moving physics bodies by a single blast or simultaneous blasts.
            if (HasComp<ItemComponent>(uid))
            {
                if (remainingItemThrows <= 0 || _remainingItemThrowsThisTick <= 0)
                    return;

                remainingItemThrows--;
                _remainingItemThrowsThisTick--;
            }

            var pos = _transformSystem.GetWorldPosition(xform);
            var dir = pos - epicenter.Position;
            if (dir.IsLengthZero())
                dir = _robustRandom.NextVector2().Normalized();
            _throwingSystem.TryThrow(
                uid,
                dir,
                physics,
                xform,
                _projectileQuery,
                throwForce);
            if (trace.Id != 0 && HasComp<Content.Shared.Throwing.ThrownItemComponent>(uid))
                _combatTrace.BlastEffect(trace, cause, uid, epicenter, throwForce, "отброшен");
        }
    }

    /// <summary>
    ///     Tries to damage floor tiles. Not to be confused with the function that damages entities intersecting the
    ///     grid tile.
    /// </summary>
    public void DamageFloorTile(TileRef tileRef,
        float effectiveIntensity,
        int maxTileBreak,
        bool canCreateVacuum,
        List<(Vector2i GridIndices, Tile Tile)> damagedTiles,
        ExplosionPrototype type)
    {
        using var measurement = MeasureConsequence(ConsequencePhase.FloorDamage, tileRef.GridUid);
        if (_tileDefinitionManager[tileRef.Tile.TypeId] is not ContentTileDefinition tileDef
            || tileDef.Indestructible || _turf.IsFixedDrillFloor(tileRef))
            return;

        // Mono
        if (tileDef.Indestructible)
            return;

        if (!CanCreateVacuum)
            canCreateVacuum = false;
        else if (tileDef.MapAtmosphere)
            canCreateVacuum = true; // is already a vacuum.

        int tileBreakages = 0;
        var protectGround = _turf.IsIndestructibleGround(tileRef.GridUid);
        while (maxTileBreak > tileBreakages && _robustRandom.Prob(type.TileBreakChance(effectiveIntensity)))
        {
            if (protectGround && tileDef.IsSubFloor)
                break;

            tileBreakages++;
            effectiveIntensity -= type.TileBreakRerollReduction;

            // does this have a base-turf that we can break it down to?
            if (string.IsNullOrEmpty(tileDef.BaseTurf))
                break;

            if (_tileDefinitionManager[tileDef.BaseTurf] is not ContentTileDefinition newDef)
                break;

            if (protectGround && (newDef.TileId == 0 || newDef.ID == "Lattice"))
                break;

            if (newDef.MapAtmosphere && !canCreateVacuum)
                break;

            tileDef = newDef;
        }

        if (tileDef.TileId == tileRef.Tile.TypeId)
            return;

        damagedTiles.Add((tileRef.GridIndices, new Tile(tileDef.TileId)));
    }
}

/// <summary>
///     This is a data class that stores information about the area affected by an explosion, for processing by <see
///     cref="ExplosionSystem"/>.
/// </summary>
/// <remarks>
///     This is basically the output of <see cref="ExplosionSystem.GetExplosionTiles()"/>, but with some utility functions for
///     iterating over the tiles, along with the ability to keep track of what entities have already been damaged by
///     this explosion.
/// </remarks>
sealed class Explosion : IDisposable
{
    /// <summary>
    ///     For every grid (+ space) that the explosion reached, this data struct stores information about the tiles and
    ///     caches the entity-lookup component so that it doesn't have to be re-fetched for every tile.
    /// </summary>
    struct ExplosionData
    {
        /// <summary>
        ///     The tiles that the explosion damaged, grouped by the iteration (can be thought of as the distance from the epicenter)
        /// </summary>
        public Dictionary<int, List<Vector2i>> TileLists;

        /// <summary>
        ///     Lookup component for this grid (or space/map).
        /// </summary>
        public Entity<BroadphaseComponent> Lookup;

        /// <summary>
        ///     The actual grid that this corresponds to. If null, this implies space.
        /// </summary>
        public Entity<MapGridComponent>? MapGrid;
    }

    private readonly List<ExplosionData> _explosionData = new();

    /// <summary>
    ///     The explosion intensity associated with each tile iteration.
    /// </summary>
    private readonly List<float> _tileSetIntensity;

    /// <summary>
    ///     Used to avoid applying explosion effects repeatedly to the same entity. Particularly important if the
    ///     explosion throws this entity, as then it will be moving while the explosion is happening.
    /// </summary>
    public readonly HashSet<EntityUid> ProcessedEntities = new();

    /// <summary>
    ///     This integer tracks how much of this explosion has been processed.
    /// </summary>
    public int CurrentIteration { get; private set; } = 0;

    /// <summary>
    ///     The prototype for this explosion. Determines tile break chance, damage, etc.
    /// </summary>
    public readonly ExplosionPrototype ExplosionType;

    /// <summary>
    ///     The center of the explosion. Used for physics throwing. Also used to identify the map on which the explosion is happening.
    /// </summary>
    public readonly MapCoordinates Epicenter;

    /// <summary>
    ///     The matrix that defines the reference frame for the explosion in space.
    /// </summary>
    private readonly Matrix3x2 _spaceMatrix;

    /// <summary>
    ///     Inverse of <see cref="_spaceMatrix"/>
    /// </summary>
    private readonly Matrix3x2 _invSpaceMatrix;

    /// <summary>
    ///     Have all the tiles on all the grids been processed?
    /// </summary>
    private bool _effectsFinished;
    public bool FinishedProcessing => _effectsFinished && _tileCommit.Finished;

    // Variables used for enumerating over tiles, grids, etc
    private DamageSpecifier _currentDamage = default!;
#if DEBUG
    private DamageSpecifier? _expectedDamage;
#endif
    private Entity<BroadphaseComponent> _currentLookup = default!;
    private Entity<MapGridComponent>? _currentGrid;
    private float _currentIntensity;
    private float _currentThrowForce;
    private int _remainingItemThrows = 256;
    private List<Vector2i>.Enumerator _currentEnumerator;
    private int _currentDataIndex;

    /// <summary>
    ///     The set of tiles that need to be updated when the explosion has finished processing. Used to avoid having
    ///     the explosion trigger chunk regeneration & shuttle-system processing every tick.
    /// </summary>
    private readonly ExplosionSystem.TileWork _work = new();
    internal int RetainedTargets => _work.Targets.Count;
    private readonly ExplosionTileCommit _tileCommit;
    private readonly Func<bool> _hasTimeRemaining;

    // Entity Queries
    private readonly EntityQuery<TransformComponent> _xformQuery;
    private readonly EntityQuery<PhysicsComponent> _physicsQuery;
    private readonly EntityQuery<DamageableComponent> _damageQuery;
    private readonly EntityQuery<ProjectileComponent> _projectileQuery;
    private readonly EntityQuery<TagComponent> _tagQuery;

    /// <summary>
    ///     Total area that the explosion covers.
    /// </summary>
    public readonly int Area;

    /// <summary>
    ///     factor used to scale the tile break chances.
    /// </summary>
    private readonly float _tileBreakScale;

    /// <summary>
    ///     Maximum number of times that an explosion will break a single tile.
    /// </summary>
    private readonly int _maxTileBreak;

    /// <summary>
    ///     Whether this explosion can turn non-vacuum tiles into vacuum-tiles.
    /// </summary>
    private readonly bool _canCreateVacuum;
    private readonly float _damageMultiplier;

    private readonly IEntityManager _entMan;
    private readonly ExplosionSystem _system;
    private readonly SharedMapSystem _mapSystem;
    private readonly DamageableSystem _damageable;

    public readonly EntityUid VisualEnt;

    public readonly EntityUid? Cause;
    internal CombatTraceSystem.Blast Trace;

    /// <summary>
    ///     Initialize a new instance for processing
    /// </summary>
    public Explosion(ExplosionSystem system,
        ExplosionPrototype explosionType,
        ExplosionSpaceTileFlood? spaceData,
        List<ExplosionGridTileFlood> gridData,
        List<float> tileSetIntensity,
        MapCoordinates epicenter,
        Matrix3x2 spaceMatrix,
        int area,
        float tileBreakScale,
        int maxTileBreak,
        bool canCreateVacuum,
        float damageMultiplier,
        IEntityManager entMan,
        EntityUid visualEnt,
        EntityUid? cause,
        SharedMapSystem mapSystem,
        DamageableSystem damageable)
    {
        VisualEnt = visualEnt;
        Cause = cause;
        _system = system;
        _mapSystem = mapSystem;
        ExplosionType = explosionType;
        _tileSetIntensity = tileSetIntensity;
        Epicenter = epicenter;
        Area = area;

        _tileBreakScale = tileBreakScale;
        _maxTileBreak = maxTileBreak;
        _canCreateVacuum = canCreateVacuum;
        _damageMultiplier = damageMultiplier;
        _entMan = entMan;
        _damageable = damageable;
        _tileCommit = new(entMan, mapSystem, system);
        _hasTimeRemaining = () => _system.Stopwatch.Elapsed.TotalMilliseconds < _system.SliceMilliseconds;

        _xformQuery = entMan.GetEntityQuery<TransformComponent>();
        _physicsQuery = entMan.GetEntityQuery<PhysicsComponent>();
        _damageQuery = entMan.GetEntityQuery<DamageableComponent>();
        _tagQuery = entMan.GetEntityQuery<TagComponent>();
        _projectileQuery = entMan.GetEntityQuery<ProjectileComponent>();

        if (spaceData != null)
        {
            var mapUid = mapSystem.GetMap(epicenter.MapId);

            _explosionData.Add(new()
            {
                TileLists = spaceData.TileLists,
                Lookup = (mapUid, entMan.GetComponent<BroadphaseComponent>(mapUid)),
                MapGrid = null
            });

            _spaceMatrix = spaceMatrix;
            Matrix3x2.Invert(spaceMatrix, out _invSpaceMatrix);
        }

        foreach (var grid in gridData)
        {
            _explosionData.Add(new ExplosionData
            {
                TileLists = grid.TileLists,
                Lookup = (grid.Grid, entMan.GetComponent<BroadphaseComponent>(grid.Grid)),
                MapGrid = grid.Grid,
            });
        }

        if (TryGetNextTileEnumerator())
            MoveNext();
    }

    /// <summary>
    ///     Find the next tile-enumerator. This either means retrieving a set of tiles on the next grid, or incrementing
    ///     the tile iteration by one and moving back to the first grid. This will also update the current damage, current entity-lookup, etc.
    /// </summary>
    private bool TryGetNextTileEnumerator()
    {
        while (CurrentIteration < _tileSetIntensity.Count)
        {
            _currentIntensity = _tileSetIntensity[CurrentIteration];
            var modifier = _currentIntensity
                           * _damageable.UniversalExplosionDamageModifier
                           * _damageable.UniversalAllDamageModifier
                           * _damageMultiplier;

#if DEBUG
            if (_expectedDamage != null)
            {
                // Check that explosion processing hasn't somehow accidentally mutated the damage set.
                DebugTools.Assert(_expectedDamage.Equals(_currentDamage));
                _expectedDamage = ExplosionType.DamagePerIntensity * modifier;
            }
#endif
            _currentDamage = ExplosionType.DamagePerIntensity * modifier;

            // only throw if either the explosion is small, or if this is the outer ring of a large explosion.
            var doThrow = (Area < _system.ThrowLimit || CurrentIteration > _tileSetIntensity.Count - 6) && ExplosionType.ThrowEntitiesOnExplosion; // mono
            _currentThrowForce = doThrow ? 10 * MathF.Sqrt(_currentIntensity) : 0;

            // for each grid/space tile set
            while (_currentDataIndex < _explosionData.Count)
            {
                // try get any tile hash-set corresponding to this intensity
                var tileSets = _explosionData[_currentDataIndex].TileLists;
                if (!tileSets.TryGetValue(CurrentIteration, out var tileList))
                {
                    _currentDataIndex++;
                    continue;
                }

                _currentEnumerator = tileList.GetEnumerator();
                _currentLookup = _explosionData[_currentDataIndex].Lookup;
                _currentGrid = _explosionData[_currentDataIndex].MapGrid;
                _currentDataIndex++;

                // sanity checks, in case something changed while the explosion was being processed over several ticks.
                if (_currentLookup.Comp.Deleted || _currentGrid != null && !_entMan.EntityExists(_currentGrid.Value))
                    continue;

                return true;
            }

            // All the tiles belonging to this explosion iteration have been processed. Move onto the next iteration and
            // reset the grid counter.
            CurrentIteration++;
            _currentDataIndex = 0;
        }

        // No more explosion tiles to process
        _effectsFinished = true;
        return false;
    }

    /// <summary>
    ///     Get the next tile that needs processing
    /// </summary>
    private bool MoveNext()
    {
        if (_effectsFinished)
            return false;

        while (!_effectsFinished)
        {
            if (_currentEnumerator.MoveNext())
                return true;
            else
                TryGetNextTileEnumerator();
        }

        return false;
    }

    /// <summary>
    ///     Attempt to process (i.e., damage entities) some number of grid tiles.
    /// </summary>
    public int Process(int processingTarget)
    {
        // In case the explosion terminated early last tick due to exceeding the allocated processing time, use this
        // time to update the tiles.
        SetTiles();

        int processed;
        for (processed = 0; !_effectsFinished && processed < processingTarget; processed++)
        {
            if (processed % ExplosionSystem.TileCheckIteration == 0 &&
                _system.Stopwatch.Elapsed.TotalMilliseconds > _system.SliceMilliseconds)
            {
                break;
            }

            // A grid can move to another map or gain protection while the tile is paused.
            if (_currentLookup.Comp.Deleted || _currentGrid is { } oldGrid &&
                (oldGrid.Comp.Deleted || !_xformQuery.TryGetComponent(oldGrid.Owner, out var transform) ||
                 transform.MapID != Epicenter.MapId ||
                 _entMan.TryGetComponent<ProtectedGridComponent>(oldGrid.Owner, out var protection) &&
                 protection.PreventExplosions))
            {
                _work.Clear();
                if (!MoveNext())
                    break;
                continue;
            }

            if (!_work.InSpace && _currentGrid is { } currentGrid &&
                _mapSystem.TryGetTileRef(currentGrid, currentGrid.Comp, _currentEnumerator.Current, out var tileRef) &&
                !tileRef.Tile.IsEmpty)
            {
                // damage entities on the tile. Also figures out whether there are any solid entities blocking the floor
                // from being destroyed.
                var canDamageFloor = _system.ExplodeTile(_work, _system.SliceMilliseconds, _currentLookup,
                    currentGrid,
                    _currentEnumerator.Current,
                    _currentThrowForce,
                    _currentDamage,
                    Epicenter,
                    ProcessedEntities,
                    ExplosionType.ID,
                    ExplosionType.FireStacks,
                    ExplosionType.Temperature,
                    _currentIntensity,
                    Cause,
                    Trace,
                    ref _remainingItemThrows);

                // If the floor is not blocked by some dense object, damage the floor tiles.
                if (canDamageFloor == null)
                    break;
                if (canDamageFloor.Value)
                    _system.DamageFloorTile(tileRef, _currentIntensity * _tileBreakScale, _maxTileBreak, _canCreateVacuum,
                        _tileCommit.GetChanges(currentGrid), ExplosionType);
            }
            else if (_work.InSpace || _work.Phase == ExplosionSystem.TilePhase.Lookup)
            {
                // Never replay a suspended grid tile as space if its floor vanished.
                if (!_system.ExplodeSpace(_work, _currentLookup,
                    _spaceMatrix,
                    _invSpaceMatrix,
                    _currentEnumerator.Current,
                    _currentThrowForce,
                    _currentDamage,
                    Epicenter,
                    ProcessedEntities,
                    ExplosionType.ID,
                    ExplosionType.FireStacks,
                    Cause,
                    Trace,
                    ref _remainingItemThrows))
                    break;
            }

            _work.Clear();
            if (!MoveNext())
            {
                processed++;
                break;
            }
        }

        // Update damaged/broken tiles on the grid.
        SetTiles();
        return processed;
    }

    private void SetTiles()
    {
        // Updating the grid can result in chunk collision regeneration & slow processing by the shuttle system.
        // Therefore, tile breaking may be configure to only happen at the end of an explosion, rather than during every
        // tick.
        if (!_system.IncrementalTileBreaking && !_effectsFinished)
            return;

        _tileCommit.Flush(_hasTimeRemaining, _effectsFinished);
    }

    public void Dispose()
    {
        _work.Clear();
        _tileCommit.Dispose();
    }
}

/// <summary>
/// Data needed to spawn an explosion with <see cref="ExplosionSystem.SpawnExplosion"/>.
/// </summary>
public sealed class QueuedExplosion
{
    // Mono - MapCoordinates -> EntityCoordinates
    public EntityCoordinates Epicenter;
    public ExplosionPrototype Proto = new();
    public float TotalIntensity, Slope, MaxTileIntensity, TileBreakScale;
    public float DamageMultiplier = 1f;
    public int MaxTileBreak;
    public bool CanCreateVacuum;
    public EntityUid? Cause; // The entity that exploded, for logging purposes.
    internal CombatTraceSystem.Blast Trace;
}
