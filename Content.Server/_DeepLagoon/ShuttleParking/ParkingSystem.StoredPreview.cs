using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Performance;
using Content.Shared._DeepLagoon.ShuttleParking;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    private sealed class StoredPreview(Context context, StorageRecallRequest request)
    {
        public readonly Context Context = context;
        public readonly StorageRecallRequest Request = request;
        public readonly TaskCompletionSource<ParkingRecallMap?> Completion = new();
        public Task<ParkingSlot>? Read;
        public Task<string>? Geometry;
        public Task<bool>? Current;
        public EntityUid? Grid;
        public StoredShuttle? Snapshot;
        public EntityUid? Map;
        public MapLoaderSystem.IncrementalGridLoad? Load;
    }

    private readonly Queue<StoredPreview> _storedPreviews = new();
    private readonly Dictionary<StorageRecallRequest, StoredPreview> _storedPreviewRequests =
        new(ReferenceEqualityComparer.Instance);
    private readonly Queue<IEnumerator<EntityUid>> _storedPreviewGarbage = new();
    private StoredPreview? _storedPreview;
    private Dictionary<string, ParkingPreviewGeometry.DockDefaults>? _previewDockCatalog;

    private Task<ParkingRecallMap?> QueueStoredPreview(Context context, StorageRecallRequest request)
    {
        if (!_storedPreviewRequests.TryGetValue(request, out var work))
        {
            work = new(context, request);
            _storedPreviewRequests.Add(request, work);
            _storedPreviews.Enqueue(work);
        }
        return work.Completion.Task;
    }

    private bool PreviewStillOpen(StoredPreview work) =>
        _viewers.TryGetValue(work.Context.Console, out var viewers) && viewers.Contains(work.Context.Actor) &&
        _storageRecallRequests.TryGetValue((work.Context.Console, work.Context.Actor), out var request) &&
        ReferenceEquals(request, work.Request) && GetContext(work.Context.Console, work.Context.Actor)?.Card == work.Context.Card;

    private void UpdateStoredPreviews()
    {
        // Preview cleanup has its own queue: returning a real parked ship never waits for it.
        var began = Stopwatch.GetTimestamp();
        for (var i = 0; i < 16 && _storedPreviewGarbage.TryPeek(out var garbage); i++)
        {
            if (!garbage.MoveNext()) { garbage.Dispose(); _storedPreviewGarbage.Dequeue(); }
            else CleanupPreviewEntity(garbage.Current);
            if (Stopwatch.GetElapsedTime(began).TotalMilliseconds >= .5) break;
        }
        // Drain obsolete queued requests even while the active parser is busy.
        // A player reopening the window cannot build a long stale-request backlog.
        for (var i = 0; i < 16 && _storedPreviews.TryPeek(out var queued) && !PreviewStillOpen(queued); i++)
        {
            _storedPreviews.Dequeue();
            CompleteStoredPreview(queued, null, new OperationCanceledException("Предпросмотр закрыт."));
        }
        if (_storedPreview == null)
        {
            if (!_storedPreviews.TryDequeue(out var next)) return;
            _storedPreview = next;
        }
        var work = _storedPreview;
        try
        {
            if (!PreviewStillOpen(work))
            {
                // Closing/reopening must not accumulate unbounded concurrent DB/YAML
                // workers. Retain the single slot until the old large read has finished;
                // no ECS work, waiting or additional parser is started in the meantime.
                if (work.Read is { IsCompleted: false } || work.Geometry is { IsCompleted: false } || work.Load?.IsReading == true) return;
                throw new OperationCanceledException("Предпросмотр закрыт.");
            }
            if (work.Read == null)
            {
                work.Read = _store.ReadPreviewAsync(work.Request.Owner, work.Request.Slot);
                _ = work.Read.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                return;
            }
            if (!work.Read.IsCompleted) return;
            if (work.Geometry == null)
            {
                work.Snapshot = work.Read.GetAwaiter().GetResult().Ship!;
                var snapshot = work.Snapshot;
                var catalog = _previewDockCatalog ??= ParkingPreviewGeometry.CaptureDocks(_prototypes);
                work.Geometry = Task.Run(() => ParkingPreviewGeometry.Build(snapshot.Grid, snapshot.Identity, work.Request.Owner, catalog));
                _ = work.Geometry.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                return;
            }
            if (!work.Geometry.IsCompleted) return;
            if (work.Load == null)
            {
                var geometry = work.Geometry.GetAwaiter().GetResult();
                var map = _map.CreateMap(out var mapId, runMapInit: false);
                work.Map = map;
                _map.SetPaused(mapId, true);
                EnsureComp<ParkingStagingSnapshotComponent>(map);
                EnsureComp<Content.Shared._DeepLagoon.Apartments.ApartmentIsolationComponent>(map);
                work.Load = _loader.BeginIncrementalGridLoad(mapId, () => new StringReader(geometry),
                    new DeserializationOptions { LogInvalidEntities = false }, allowPostMapInit: true);
            }
            var started = Stopwatch.GetTimestamp();
            for (var i = 0; i < 64; i++)
            {
                if (work.Grid is { } restored)
                {
                    if (work.Current == null)
                    {
                        work.Current = _store.IsPreviewCurrentAsync(work.Request.Owner, work.Request.Slot, work.Snapshot!.Checksum);
                        _ = work.Current.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    }
                    if (!work.Current.IsCompleted) return;
                    if (!work.Current.GetAwaiter().GetResult()) throw new OperationCanceledException("Сохранение изменилось.");
                    // Resolve current station obstacles against the disposable hull, without restoring equipment.
                    CompleteStoredPreview(work, BuildRecallMap(work.Context.Console, restored), null);
                    return;
                }
                if (!work.Load.MoveNext())
                {
                    if (work.Load.Grid is not { } grid) throw new InvalidDataException("Не удалось построить предпросмотр.");
                    var ship = Comp<ParkingShuttleComponent>(grid.Owner);
                    if (ship.Identity != work.Snapshot!.Identity || ship.OwnerAccount != work.Request.Owner)
                        throw new InvalidDataException("Метаданные снимка не совпадают с сохранением.");
                    EnsureComp<ParkingStagingSnapshotComponent>(grid.Owner);
                    work.Grid = grid.Owner;
                }
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 2) break;
            }
        }
        catch (Exception error) { CompleteStoredPreview(work, null, error); }
    }

    private void CompleteStoredPreview(StoredPreview work, ParkingRecallMap? result, Exception? error)
    {
        work.Load?.Dispose();
        if (work.Load != null) _storedPreviewGarbage.Enqueue(work.Load.Entities.GetEnumerator());
        if (work.Map is { } map && Exists(map)) EntityManager.System<StagedMapDeletionSystem>().Queue(map);
        _storedPreviewRequests.Remove(work.Request);
        if (ReferenceEquals(_storedPreview, work)) _storedPreview = null;
        if (error == null) work.Completion.TrySetResult(result);
        else work.Completion.TrySetException(error);
    }

    private void CleanupPreviewEntity(EntityUid entity)
    {
        if (!Exists(entity)) return;
        // The retiring map owns initialized attached subtrees. An allocated
        // transform may still only contain a raw parent ID, without membership
        // in that parent's child set; clean those entries explicitly as well.
        if (TryComp<TransformComponent>(entity, out var transform) && transform.Initialized && Exists(transform.ParentUid)) return;
        var deletion = EntityManager.System<StagedMapDeletionSystem>();
        if (HasComp<MapComponent>(entity) || HasComp<MapGridComponent>(entity)) deletion.Queue(entity);
        else deletion.DeleteBranch(entity);
    }

    private void StopStoredPreviews()
    {
        if (_storedPreview is { } current) CompleteStoredPreview(current, null, new OperationCanceledException("Раунд завершён."));
        while (_storedPreviews.TryDequeue(out var work))
            CompleteStoredPreview(work, null, new OperationCanceledException("Раунд завершён."));
        while (_storedPreviewGarbage.TryDequeue(out var garbage))
        {
            using (garbage)
                while (garbage.MoveNext())
                    CleanupPreviewEntity(garbage.Current);
        }
    }
}
