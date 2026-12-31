using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Shared.Administration;
using Content.Shared.Chunking;
using Content.Shared.Database;
using Content.Shared.Decals;
using Content.Shared.GameTicking;
using Content.Shared.Maps;
using Microsoft.Extensions.ObjectPool;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Threading;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using static Content.Shared.Decals.DecalGridComponent;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;

namespace Content.Server.Decals
{
    public sealed partial class DecalSystem : SharedDecalSystem
    {
        [Dependency] private IPlayerManager _playerManager = default!;
        [Dependency] private IServerGameStateManager _gameStates = default!;
        [Dependency] private IAdminManager _adminManager = default!;
        [Dependency] private IParallelManager _parMan = default!;
        [Dependency] private ChunkingSystem _chunking = default!;
        [Dependency] private IConfigurationManager _conf = default!;
        [Dependency] private IGameTiming _timing = default!;
        [Dependency] private IAdminLogManager _adminLogger = default!;
        private SharedMapSystem _mapSystem => Robust.Shared.IoC.IoCManager.Resolve<Robust.Shared.GameObjects.IEntityManager>().System<SharedMapSystem>();
        [Dependency] private SharedTransformSystem _transform = default!;
        [Dependency] private TurfSystem _turf = default!;

        private readonly Dictionary<NetEntity, HashSet<Vector2i>> _dirtyChunks = new();
        private readonly HashSet<EntityUid> _gridsWithRemovals = new();
        private Func<EntityUid, Box2, HashSet<Vector2i>, bool> _tryCollectSparse = default!;
        private readonly Dictionary<ICommonSession, Dictionary<NetEntity, HashSet<Vector2i>>> _previousSentChunks = new();
        private static readonly Vector2 _boundsMinExpansion = new(0.01f, 0.01f);
        private static readonly Vector2 _boundsMaxExpansion = new(1.01f, 1.01f);

        private UpdatePlayerJob _updateJob = default!;
        private List<ICommonSession> _sessions = new();

        private static readonly TimeSpan VisibilityUpdateInterval = TimeSpan.FromSeconds(0.2);
        private const int VisibilityUpdateBuckets = 6;
        private readonly Dictionary<ICommonSession, (TimeSpan Next, TimeSpan Phase)> _visibilityUpdates = new();
        private int _nextVisibilityBucket;
        private readonly Dictionary<ICommonSession, TimeSpan> _resyncRequests = new();
        private readonly Dictionary<ICommonSession, (GameTick Requested, TimeSpan Next)> _fullRequests = new();
        private readonly HashSet<ICommonSession> _restoreVisible = new();
        private const int MaxDirtyAreas = 8;
        private readonly List<(NetEntity Grid, MapId Map, Matrix3x2 Inverse, Box2 Bounds)> _dirtyAreas = new(MaxDirtyAreas);

        // If this ever gets parallelised then you'll want to increase the pooled count.
        private ObjectPool<HashSet<Vector2i>> _chunkIndexPool =
            new DefaultObjectPool<HashSet<Vector2i>>(
                new DefaultPooledObjectPolicy<HashSet<Vector2i>>(), 64);

        private ObjectPool<Dictionary<NetEntity, HashSet<Vector2i>>> _chunkViewerPool =
            new DefaultObjectPool<Dictionary<NetEntity, HashSet<Vector2i>>>(
                new DefaultPooledObjectPolicy<Dictionary<NetEntity, HashSet<Vector2i>>>(), 64);

        private EntityQuery<DecalGridComponent> _decalGridQuery; // Mono

        public override void Initialize()
        {
            base.Initialize();

            _updateJob = new UpdatePlayerJob()
            {
                System = this,
                Sessions = _sessions,
            };

            _playerManager.PlayerStatusChanged += OnPlayerStatusChanged;
            _gameStates.ClientRequestFull += OnFullStateRequest;
            _gameStates.ClientAck += OnStateAck;
            SubscribeLocalEvent<DecalGridComponent, ComponentRemove>(OnDecalDataRemoved);
            SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);

            SubscribeNetworkEvent<RequestDecalPlacementEvent>(OnDecalPlacementRequest);
            SubscribeNetworkEvent<RequestDecalRemovalEvent>(OnDecalRemovalRequest);
            SubscribeNetworkEvent<RequestDecalChunkResyncEvent>(OnChunkResyncRequest);
            SubscribeLocalEvent<PostGridSplitEvent>(OnGridSplit);
            SubscribeLocalEvent<GridRemovalEvent>(args => _gridsWithRemovals.Remove(args.EntityUid));
            _tryCollectSparse = TryCollectSparse;

            SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
            Subs.CVar(_conf, CVars.NetPVS, OnPvsToggle, true);
            Subs.CVar(_conf, CVars.NetMaxUpdateRange, _ => _visibilityUpdates.Clear());

            _decalGridQuery = GetEntityQuery<DecalGridComponent>(); // Mono
        }

        private void OnRoundCleanup(RoundRestartCleanupEvent ev)
        {
            foreach (var sent in _previousSentChunks.Values)
                ReturnToPoolContents(sent);
            _previousSentChunks.Clear();
            _visibilityUpdates.Clear();
            _resyncRequests.Clear();
            _fullRequests.Clear();
            _restoreVisible.Clear();
            _dirtyChunks.Clear();
            _gridsWithRemovals.Clear();
            _dirtyAreas.Clear();
            _sessions.Clear();
            _nextVisibilityBucket = 0;
        }

        private void OnPvsToggle(bool value)
        {
            if (value == PvsEnabled)
                return;

            PvsEnabled = value;
            _fullRequests.Clear();
            _restoreVisible.Clear();
            _sessions.Clear();
            _visibilityUpdates.Clear();

            if (value)
                return;

            foreach (var playerData in _previousSentChunks.Values)
            {
                ReturnToPoolContents(playerData);
            }

            var query = AllEntityQuery<DecalGridComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out var grid, out var meta))
            {
                grid.ForceTick = _timing.CurTick;
                Dirty(uid, grid, meta);
            }
        }

        private void OnDecalDataRemoved(EntityUid uid, DecalGridComponent component, ComponentRemove args)
        {
            // Tooling can replace a grid's entire component without a tile change.
            // A replacement in the same tick must clear the old indices as well.
            if (TerminatingOrDeleted(uid) || !HasComp<MapGridComponent>(uid) ||
                component.ChunkCollection.ChunkCollection.Count == 0)
                return;

            _gridsWithRemovals.Add(uid);
            foreach (var (index, chunk) in component.ChunkCollection.ChunkCollection)
                DirtyChunk(uid, index, chunk);
        }

        private void OnGridSplit(ref PostGridSplitEvent ev)
        {
            if (!TryComp(ev.OldGrid, out DecalGridComponent? oldComp))
                return;

            if (!TryComp(ev.Grid, out DecalGridComponent? newComp))
                return;

            // Transfer decals over to the new grid.
            var enumerator = _mapSystem.GetAllTilesEnumerator(ev.Grid, Comp<MapGridComponent>(ev.Grid));

            var oldChunkCollection = oldComp.ChunkCollection.ChunkCollection;
            var chunkCollection = newComp.ChunkCollection.ChunkCollection;

            while (enumerator.MoveNext(out var tile))
            {
                var tilePos = (Vector2) tile.Value.GridIndices;
                var chunkIndices = GetChunkIndices(tilePos);

                if (!oldChunkCollection.TryGetValue(chunkIndices, out var oldChunk))
                    continue;

                var bounds = new Box2(tilePos - _boundsMinExpansion, tilePos + _boundsMaxExpansion);
                var toRemove = new RemQueue<uint>();

                foreach (var (oldDecalId, decal) in oldChunk.Decals)
                {
                    if (!bounds.Contains(decal.Coordinates))
                        continue;

                    var newDecalId = newComp.ChunkCollection.NextDecalId++;
                    var newChunk = chunkCollection.GetOrNew(chunkIndices);
                    newChunk.Decals[newDecalId] = decal;
                    newComp.DecalIndex[newDecalId] = chunkIndices;
                    toRemove.Add(oldDecalId);
                }

                foreach (var oldDecalId in toRemove)
                {
                    oldChunk.Decals.Remove(oldDecalId);
                    oldComp.DecalIndex.Remove(oldDecalId);
                }

                DirtyChunk(ev.Grid, chunkIndices, chunkCollection.GetOrNew(chunkIndices));

                if (oldChunk.Decals.Count == 0)
                    oldChunkCollection.Remove(chunkIndices);

                if (toRemove.List?.Count > 0)
                    DirtyChunk(ev.OldGrid, chunkIndices, oldChunk);
            }
        }

        public override void Shutdown()
        {
            base.Shutdown();

            _playerManager.PlayerStatusChanged -= OnPlayerStatusChanged;
            _gameStates.ClientRequestFull -= OnFullStateRequest;
            _gameStates.ClientAck -= OnStateAck;
            _visibilityUpdates.Clear();
            _resyncRequests.Clear();
            _fullRequests.Clear();
            _restoreVisible.Clear();
        }

        private void OnTileChanged(ref TileChangedEvent args)
        {
            if (!TryComp(args.Entity, out DecalGridComponent? grid))
                return;

            var toDelete = new HashSet<uint>();

            foreach (var change in args.Changes)
            {
                if (!_turf.IsSpace(change.NewTile))
                    continue;

                var indices = GetChunkIndices(change.GridIndices);

                if (!grid.ChunkCollection.ChunkCollection.TryGetValue(indices, out var chunk))
                    continue;

                toDelete.Clear();

                foreach (var (uid, decal) in chunk.Decals)
                {
                    if (new Vector2((int)Math.Floor(decal.Coordinates.X), (int)Math.Floor(decal.Coordinates.Y)) ==
                        change.GridIndices)
                    {
                        toDelete.Add(uid);
                    }
                }

                if (toDelete.Count == 0)
                    continue;

                foreach (var decalId in toDelete)
                {
                    grid.DecalIndex.Remove(decalId);
                    chunk.Decals.Remove(decalId);
                }

                DirtyChunk(args.Entity, indices, chunk);
                if (chunk.Decals.Count == 0)
                    grid.ChunkCollection.ChunkCollection.Remove(indices);
            }
        }

        private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs e)
        {
            switch (e.NewStatus)
            {
                case SessionStatus.InGame:
                    if (_previousSentChunks.TryGetValue(e.Session, out var previous))
                        ReturnToPoolContents(previous);
                    _previousSentChunks[e.Session] = new();
                    _visibilityUpdates[e.Session] = NewVisibilitySchedule();
                    break;
                case SessionStatus.Disconnected:
                    if (_previousSentChunks.Remove(e.Session, out var sent))
                        ReturnToPoolContents(sent);
                    _visibilityUpdates.Remove(e.Session);
                    _resyncRequests.Remove(e.Session);
                    _fullRequests.Remove(e.Session);
                    _restoreVisible.Remove(e.Session);
                    break;
            }
        }

        private void OnDecalPlacementRequest(RequestDecalPlacementEvent ev, EntitySessionEventArgs eventArgs)
        {
            if (eventArgs.SenderSession is not { } session)
                return;

            // bad
            if (!_adminManager.HasAdminFlag(session, AdminFlags.Spawn))
                return;

            var coordinates = GetCoordinates(ev.Coordinates);

            if (!coordinates.IsValid(EntityManager))
                return;

            if (!TryAddDecal(ev.Decal, coordinates, out _))
                return;

            if (eventArgs.SenderSession.AttachedEntity != null)
            {
                _adminLogger.Add(LogType.CrayonDraw, LogImpact.High,
                    $"{ToPrettyString(eventArgs.SenderSession.AttachedEntity.Value):actor} drew a {ev.Decal.Color} {ev.Decal.Id} at {ev.Coordinates}");
            }
            else
            {
                _adminLogger.Add(LogType.CrayonDraw, LogImpact.High,
                    $"{eventArgs.SenderSession.Name} drew a {ev.Decal.Color} {ev.Decal.Id} at {ev.Coordinates}");
            }
        }

        private void OnDecalRemovalRequest(RequestDecalRemovalEvent ev, EntitySessionEventArgs eventArgs)
        {
            if (eventArgs.SenderSession is not { } session)
                return;

            // bad
            if (!_adminManager.HasAdminFlag(session, AdminFlags.Spawn))
                return;

            var coordinates = GetCoordinates(ev.Coordinates);

            if (!coordinates.IsValid(EntityManager))
                return;

            var gridId = _transform.GetGrid(coordinates);

            if (gridId == null)
                return;

            // Exodus-Start remove only the topmost decal per click instead of wiping the whole tile.
            // Original behaviour removed every decal in range:
            // // remove all decals on the same tile
            // foreach (var (decalId, decal) in GetDecalsInRange(gridId.Value, ev.Coordinates.Position))
            // {
            //     if (eventArgs.SenderSession.AttachedEntity != null)
            //     {
            //         _adminLogger.Add(LogType.CrayonDraw, LogImpact.High,
            //             $"{ToPrettyString(eventArgs.SenderSession.AttachedEntity.Value):actor} removed a {decal.Color} {decal.Id} at {ev.Coordinates}");
            //     }
            //     else
            //     {
            //         _adminLogger.Add(LogType.CrayonDraw, LogImpact.High,
            //             $"{eventArgs.SenderSession.Name} removed a {decal.Color} {decal.Id} at {ev.Coordinates}");
            //     }
            //
            //     RemoveDecal(gridId.Value, decalId);
            // }

            // Pick the decal on top (highest ZIndex, then highest id).
            (uint Index, Decal Decal)? topmost = null;
            foreach (var entry in GetDecalsInRange(gridId.Value, ev.Coordinates.Position))
            {
                if (topmost is not { } top
                    || entry.Decal.ZIndex > top.Decal.ZIndex
                    || (entry.Decal.ZIndex == top.Decal.ZIndex && entry.Index > top.Index))
                {
                    topmost = entry;
                }
            }

            if (topmost is not { } target)
                return;

            if (eventArgs.SenderSession.AttachedEntity != null)
            {
                _adminLogger.Add(LogType.CrayonDraw, LogImpact.High,
                    $"{ToPrettyString(eventArgs.SenderSession.AttachedEntity.Value):actor} removed a {target.Decal.Color} {target.Decal.Id} at {ev.Coordinates}");
            }
            else
            {
                _adminLogger.Add(LogType.CrayonDraw, LogImpact.High,
                    $"{eventArgs.SenderSession.Name} removed a {target.Decal.Color} {target.Decal.Id} at {ev.Coordinates}");
            }

            RemoveDecal(gridId.Value, target.Index);
            // Exodus-End
        }

        protected override void DirtyChunk(EntityUid uid, Vector2i chunkIndices, DecalChunk chunk)
        {
            var id = GetNetEntity(uid);
            chunk.LastModified = _timing.CurTick;
            // Keep explicit clears on re-entry even after the last decal, a grid
            // split or a tile deletion. At most one marker per affected live grid.
            if (chunk.Decals.Count == 0 && !TerminatingOrDeleted(uid))
                _gridsWithRemovals.Add(uid);
            // Never exhaust the viewer pool or retain a large map edit in it.
            if (!_dirtyChunks.TryGetValue(id, out var dirty))
                _dirtyChunks[id] = dirty = new();
            dirty.Add(chunkIndices);
        }

        public bool TryAddDecal(string id, EntityCoordinates coordinates, out uint decalId, Color? color = null, Angle? rotation = null, int zIndex = 0, bool cleanable = false)
        {
            rotation ??= Angle.Zero;
            var decal = new Decal(coordinates.Position, id, color, rotation.Value, zIndex, cleanable);

            return TryAddDecal(decal, coordinates, out decalId);
        }

        public bool TryAddDecal(Decal decal, EntityCoordinates coordinates, out uint decalId)
        {
            decalId = 0;

            if (!PrototypeManager.HasIndex<DecalPrototype>(decal.Id))
                return false;

            var gridId = _transform.GetGrid(coordinates);
            if (!TryComp(gridId, out MapGridComponent? grid))
                return false;

            if (_turf.IsSpace(_mapSystem.GetTileRef(gridId.Value, grid, coordinates)))
                return false;

            if (!TryComp(gridId, out DecalGridComponent? comp))
                return false;

            decalId = comp.ChunkCollection.NextDecalId++;
            var chunkIndices = GetChunkIndices(decal.Coordinates);
            var chunk = comp.ChunkCollection.ChunkCollection.GetOrNew(chunkIndices);
            chunk.Decals[decalId] = decal;
            comp.DecalIndex[decalId] = chunkIndices;
            DirtyChunk(gridId.Value, chunkIndices, chunk);

            return true;
        }

        public override bool RemoveDecal(EntityUid gridId, uint decalId, DecalGridComponent? component = null)
            => RemoveDecalInternal(gridId, decalId, out _, component);

        public override HashSet<(uint Index, Decal Decal)> GetDecalsInRange(EntityUid gridId, Vector2 position, float distance = 0.75f, Func<Decal, bool>? validDelegate = null)
        {
            var decalIds = new HashSet<(uint, Decal)>();
            var chunkCollection = ChunkCollection(gridId);
            var chunkIndices = GetChunkIndices(position);
            if (chunkCollection == null || !chunkCollection.TryGetValue(chunkIndices, out var chunk))
                return decalIds;

            foreach (var (uid, decal) in chunk.Decals)
            {
                if ((position - decal.Coordinates - new Vector2(0.5f, 0.5f)).Length() > distance)
                    continue;

                if (validDelegate == null || validDelegate(decal))
                {
                    decalIds.Add((uid, decal));
                }
            }

            return decalIds;
        }

        public HashSet<(uint Index, Decal Decal)> GetDecalsIntersecting(EntityUid gridUid, Box2 bounds, DecalGridComponent? component = null)
        {
            var decalIds = new HashSet<(uint, Decal)>();
            var chunkCollection = ChunkCollection(gridUid, component);

            if (chunkCollection == null)
                return decalIds;

            var chunks = new ChunkIndicesEnumerator(bounds, ChunkSize);

            while (chunks.MoveNext(out var chunkOrigin))
            {
                if (!chunkCollection.TryGetValue(chunkOrigin.Value, out var chunk))
                    continue;

                foreach (var (id, decal) in chunk.Decals)
                {
                    if (!bounds.Contains(decal.Coordinates))
                        continue;

                    decalIds.Add((id, decal));
                }
            }

            return decalIds;
        }

        /// <summary>
        ///     Changes a decals position. Note this will actually result in a new decal being created, possibly on a new grid or chunk.
        /// </summary>
        /// <remarks>
        ///     If the new position is invalid, this will result in the decal getting deleted.
        /// </remarks>
        public bool SetDecalPosition(EntityUid gridId, uint decalId, EntityCoordinates coordinates, DecalGridComponent? comp = null)
        {
            if (!Resolve(gridId, ref comp))
                return false;

            if (!RemoveDecalInternal(gridId, decalId, out var removed, comp))
                return false;

            return TryAddDecal(removed.WithCoordinates(coordinates.Position), coordinates, out _);
        }

        private bool ModifyDecal(EntityUid gridId, uint decalId, Func<Decal, Decal> modifyDecal, DecalGridComponent? comp = null)
        {
            if (!Resolve(gridId, ref comp))
                return false;

            if (!comp.DecalIndex.TryGetValue(decalId, out var indices))
                return false;

            var chunk = comp.ChunkCollection.ChunkCollection[indices];
            var decal = chunk.Decals[decalId];
            chunk.Decals[decalId] = modifyDecal(decal);
            DirtyChunk(gridId, indices, chunk);
            return true;
        }

        public bool SetDecalColor(EntityUid gridId, uint decalId, Color? value, DecalGridComponent? comp = null)
            => ModifyDecal(gridId, decalId, x => x.WithColor(value), comp);

        public bool SetDecalRotation(EntityUid gridId, uint decalId, Angle value, DecalGridComponent? comp = null)
            => ModifyDecal(gridId, decalId, x => x.WithRotation(value), comp);

        public bool SetDecalZIndex(EntityUid gridId, uint decalId, int value, DecalGridComponent? comp = null)
            => ModifyDecal(gridId, decalId, x => x.WithZIndex(value), comp);

        public bool SetDecalCleanable(EntityUid gridId, uint decalId, bool value, DecalGridComponent? comp = null)
            => ModifyDecal(gridId, decalId, x => x.WithCleanable(value), comp);

        public bool SetDecalId(EntityUid gridId, uint decalId, string id, DecalGridComponent? comp = null)
        {
            if (!PrototypeManager.HasIndex<DecalPrototype>(id))
                throw new ArgumentOutOfRangeException($"Tried to set decal id to invalid prototypeid: {id}");

            return ModifyDecal(gridId, decalId, x => x.WithId(id), comp);
        }


        public override void Update(float frameTime)
        {
            base.Update(frameTime);

            var changed = _dirtyChunks.Count > 0;
            _dirtyAreas.Clear();
            foreach (var (ent, indices) in _dirtyChunks)
            {
                if (TryGetEntity(ent, out var uid) &&
                    _decalGridQuery.TryComp(uid, out var decals))
                {
                    Dirty(uid.Value, decals);
                    if (PvsEnabled && _dirtyChunks.Count <= MaxDirtyAreas && indices.Count <= MaxDirtyAreas &&
                        TryComp<TransformComponent>(uid, out var grid))
                    {
                        var bounds = Box2.Empty;
                        foreach (var index in indices)
                        {
                            var min = (Vector2)index * ChunkSize;
                            var chunk = new Box2(min, min + new Vector2(ChunkSize));
                            bounds = bounds.IsEmpty() ? chunk : bounds.Union(chunk);
                        }
                        _dirtyAreas.Add((ent, grid.MapID, _transform.GetInvWorldMatrix(grid), bounds));
                    }
                }
            }

            if (PvsEnabled)
            {
                _sessions.Clear();
                var nowTicks = _timing.CurTime.Ticks;
                var intervalTicks = VisibilityUpdateInterval.Ticks;
                var intervalStart = nowTicks / intervalTicks * intervalTicks;
                var view = _dirtyAreas.Count > 0
                    ? Box2.UnitCentered.Scale(_conf.GetCVar(CVars.NetMaxUpdateRange)).Enlarged(ChunkSize)
                    : default;

                foreach (var session in _playerManager.Sessions)
                {
                    if (session.Status != SessionStatus.InGame)
                        continue;

                    if (!_visibilityUpdates.TryGetValue(session, out var schedule))
                    {
                        // A session can survive a round restart without rejoining.
                        if (!_previousSentChunks.ContainsKey(session))
                            _previousSentChunks.Add(session, new());
                        schedule = NewVisibilitySchedule();
                    }

                    if (nowTicks < schedule.Next.Ticks && (!changed ||
                        _dirtyAreas.Count == _dirtyChunks.Count && !MaySeeChanges(session, view)))
                        continue;

                    _sessions.Add(session);
                    var next = intervalStart + schedule.Phase.Ticks;
                    if (next <= nowTicks)
                        next += intervalTicks;
                    _visibilityUpdates[session] = (TimeSpan.FromTicks(next), schedule.Phase);
                }

                if (_sessions.Count > 0)
                    ProcessViewers(_updateJob, _sessions.Count);
                _restoreVisible.Clear();
            }

            _dirtyChunks.Clear();
        }

        private void ProcessViewers(IParallelRobustJob job, int count)
        {
            // Keep the normal path for small and mass updates. Regular buckets
            // also run on the caller, without a thread-pool completion barrier.
            if (count > 32 || count <= job.BatchSize * job.MinimumBatchParallel)
            {
                _parMan.ProcessNow(job, count);
                return;
            }

            // Preserve the parallel manager's exception boundary for each
            // range so a failure cannot strand every subsequent recipient.
            for (var start = 0; start < count; start += job.BatchSize)
            {
                try
                {
                    job.ExecuteRange(start, Math.Min(start + job.BatchSize, count));
                }
                catch (Exception ex)
                {
                    Log.Error($"Error processing decal visibility range: {ex}");
                }
            }
        }

        // A dirty chunk must reach both previous observers and viewers that
        // just entered range. Use the same bounds and inverse transform as
        // ChunkingSystem, including remote views. The normal periodic check
        // still handles all movement. Large edits use the full update path.
        private bool MaySeeChanges(ICommonSession session, Box2 view)
        {
            var previous = _previousSentChunks[session];
            foreach (var area in _dirtyAreas)
                if (previous.ContainsKey(area.Grid))
                    return true;

            if (session.AttachedEntity is not { } player)
                return false;
            if (SeesDirtyArea(player, view))
                return true;
            foreach (var eye in session.ViewSubscriptions)
                if (SeesDirtyArea(eye, view))
                    return true;
            return false;
        }

        private bool SeesDirtyArea(EntityUid viewer, Box2 view)
        {
            if (!TryComp<TransformComponent>(viewer, out var transform))
                return false;

            var worldView = view.Translated(_transform.GetWorldPosition(transform));
            foreach (var area in _dirtyAreas)
                if (area.Map == transform.MapID && area.Inverse.TransformBox(worldView).Intersects(area.Bounds))
                    return true;
            return false;
        }

        private (TimeSpan Next, TimeSpan Phase) NewVisibilitySchedule()
        {
            var bucket = _nextVisibilityBucket;
            _nextVisibilityBucket = (bucket + 1) % VisibilityUpdateBuckets;
            return (TimeSpan.Zero, TimeSpan.FromTicks(VisibilityUpdateInterval.Ticks * bucket / VisibilityUpdateBuckets));
        }

        // A full game state can omit nearby grids until a later page. The client
        // deletes them on reset, including decals that are normally sent only once.
        private void OnFullStateRequest(ICommonSession session, GameTick tick, NetEntity? missing)
        {
            if (!PvsEnabled || session.Status != SessionStatus.InGame)
                return;

            var now = _timing.RealTime;
            if (_fullRequests.TryGetValue(session, out var request) &&
                (request.Requested != GameTick.Zero || now < request.Next))
                return;

            _fullRequests[session] = (_timing.CurTick, now + TimeSpan.FromSeconds(1));
        }

        private void OnStateAck(ICommonSession session, GameTick tick)
        {
            if (_fullRequests.Count == 0 || !_fullRequests.TryGetValue(session, out var request) ||
                request.Requested == GameTick.Zero || tick < request.Requested || tick >= _timing.CurTick)
                return;

            // Entity events are applied in source tick order. Send only after
            // this recipient has received a state at or after their reset.
            _fullRequests[session] = (GameTick.Zero, request.Next);
            _restoreVisible.Add(session);
            _visibilityUpdates.Remove(session);
        }

        private void OnChunkResyncRequest(RequestDecalChunkResyncEvent ev, EntitySessionEventArgs args)
        {
            var session = args.SenderSession;
            var now = _timing.RealTime;
            if (session.Status != SessionStatus.InGame || !PvsEnabled
                || _resyncRequests.TryGetValue(session, out var next) && now < next)
                return;
            _resyncRequests[session] = now + TimeSpan.FromSeconds(1);
            if (_previousSentChunks.TryGetValue(session, out var sent))
                ReturnToPoolContents(sent);
            _visibilityUpdates.Remove(session);
        }

        private void ReturnToPoolContents(Dictionary<NetEntity, HashSet<Vector2i>> chunks)
        {
            foreach (var indices in chunks.Values)
            {
                indices.Clear();
                _chunkIndexPool.Return(indices);
            }
            chunks.Clear();
        }

        private bool TryCollectSparse(EntityUid uid, Box2 worldBounds, HashSet<Vector2i> indices)
        {
            if (_gridsWithRemovals.Contains(uid) || !_decalGridQuery.TryComp(uid, out var grid))
                return false;

            var chunks = grid.ChunkCollection.ChunkCollection;
            if (chunks.Count == 0)
                return true;
            if (chunks.Count > 8)
                return false;

            // Match ChunkIndicesEnumerator exactly, including its inclusive upper bound.
            var bounds = _transform.GetInvWorldMatrix(uid).TransformBox(worldBounds);
            var min = GetChunkIndices(bounds.BottomLeft);
            var max = GetChunkIndices(bounds.TopRight);
            foreach (var index in chunks.Keys)
                if (index.X >= min.X && index.X <= max.X && index.Y >= min.Y && index.Y <= max.Y)
                    indices.Add(index);
            return true;
        }

        public void UpdatePlayer(ICommonSession player)
        {
            var previouslySent = _previousSentChunks[player];
            var restore = _restoreVisible.Contains(player);
            // Reconnection, resync, a new round and PVS toggling all require a
            // complete snapshot, including explicit clears for unknown client data.
            var chunksInRange = _chunking.GetChunksForSession(player, ChunkSize, _chunkIndexPool, _chunkViewerPool,
                tryCollect: previouslySent.Count == 0 ? null : _tryCollectSparse);
            var staleChunks = _chunkViewerPool.Get();

            // Get any chunks not in range anymore
            // Then, remove them from previousSentChunks (for stuff like grids out of range)
            // and also mark them as stale for networking.

            foreach (var (netGrid, oldIndices) in previouslySent)
            {
                // Mark the whole grid as stale and flag for removal.
                if (!chunksInRange.TryGetValue(netGrid, out var chunks))
                {
                    previouslySent.Remove(netGrid);

                    // Was the grid deleted?
                    if (oldIndices.Count != 0 && TryGetEntity(netGrid, out var gridId) && HasComp<MapGridComponent>(gridId.Value))
                    {
                        // no -> add it to the list of stale chunks
                        staleChunks[netGrid] = oldIndices;
                    }
                    else
                    {
                        // If the grid was deleted then don't worry about telling the client to delete the chunk.
                        oldIndices.Clear();
                        _chunkIndexPool.Return(oldIndices);
                    }

                    continue;
                }

                if (oldIndices.Count == 0)
                    continue;

                var elmo = _chunkIndexPool.Get();

                // Get individual stale chunks.
                foreach (var chunk in oldIndices)
                {
                    if (chunks.Contains(chunk))
                        continue;

                    elmo.Add(chunk);
                }

                if (elmo.Count == 0)
                {
                    _chunkIndexPool.Return(elmo);
                    continue;
                }

                staleChunks.Add(netGrid, elmo);
            }

            var updatedChunks = _chunkViewerPool.Get();
            foreach (var (netGrid, gridChunks) in chunksInRange)
            {
                if (gridChunks.Count == 0)
                {
                    if (previouslySent.TryGetValue(netGrid, out var old))
                    {
                        old.Clear();
                        _chunkIndexPool.Return(old);
                    }
                    previouslySent[netGrid] = gridChunks;
                    continue;
                }

                var newChunks = _chunkIndexPool.Get();
                _dirtyChunks.TryGetValue(netGrid, out var dirtyChunks);

                if (!previouslySent.TryGetValue(netGrid, out var previousChunks))
                    newChunks.UnionWith(gridChunks);
                else
                {
                    var restoreChunks = restore && _decalGridQuery.TryComp(GetEntity(netGrid), out var component)
                        ? component.ChunkCollection.ChunkCollection
                        : null;
                    foreach (var index in gridChunks)
                    {
                        if (!previousChunks.Contains(index) || dirtyChunks != null && dirtyChunks.Contains(index) ||
                            restoreChunks != null && restoreChunks.TryGetValue(index, out var chunk) && chunk.Decals.Count > 0)
                            newChunks.Add(index);
                    }

                    previousChunks.Clear();
                    _chunkIndexPool.Return(previousChunks);
                }

                previouslySent[netGrid] = gridChunks;

                if (newChunks.Count == 0)
                    _chunkIndexPool.Return(newChunks);
                else
                    updatedChunks[netGrid] = newChunks;
            }

            //send all gridChunks to client
            SendChunkUpdates(player, updatedChunks, staleChunks);
            // The sets now belong to previouslySent; only return the empty outer dictionary.
            chunksInRange.Clear();
            _chunkViewerPool.Return(chunksInRange);
        }

        private void ReturnToPool(Dictionary<NetEntity, HashSet<Vector2i>> chunks)
        {
            ReturnToPoolContents(chunks);
            _chunkViewerPool.Return(chunks);
        }

        private void SendChunkUpdates(
            ICommonSession session,
            Dictionary<NetEntity, HashSet<Vector2i>> updatedChunks,
            Dictionary<NetEntity, HashSet<Vector2i>> staleChunks)
        {
            if (updatedChunks.Count == 0 && staleChunks.Count == 0)
            {
                ReturnToPool(updatedChunks);
                ReturnToPool(staleChunks);
                return;
            }

            var message = new DecalChunkUpdateEvent { RemovedChunks = staleChunks };
            foreach (var (netGrid, chunks) in updatedChunks)
            {
                var gridId = GetEntity(netGrid);

                var collection = ChunkCollection(gridId);
                if (collection == null)
                    continue;

                Dictionary<Vector2i, DecalChunk>? gridChunks = null;
                staleChunks.TryGetValue(netGrid, out var removed);
                foreach (var indices in chunks)
                {
                    if (collection.TryGetValue(indices, out var chunk) && chunk.Decals.Count > 0)
                    {
                        (gridChunks ??= new()).Add(indices, chunk);
                        continue;
                    }

                    // Explicit removal clears both cached and pending decals,
                    // including the last decal removed during resynchronization.
                    removed ??= staleChunks[netGrid] = _chunkIndexPool.Get();
                    removed.Add(indices);
                }
                if (gridChunks != null)
                    message.Data[netGrid] = gridChunks;
            }

            if (message.Data.Count != 0 || staleChunks.Count != 0)
                RaiseNetworkEvent(message, session);

            ReturnToPool(updatedChunks);
            ReturnToPool(staleChunks);
        }

        #region Jobs

        /// <summary>
        /// Updates per-player data for decals.
        /// </summary>
        private sealed class UpdatePlayerJob : IParallelRobustJob
        {
            public int BatchSize => 2;

            public required DecalSystem System;

            public required List<ICommonSession> Sessions;

            public void Execute(int index)
            {
                System.UpdatePlayer(Sessions[index]);
            }
        }

        #endregion
    }
}
