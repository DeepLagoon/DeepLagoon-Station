using System.Diagnostics;
using System.IO;
using Content.Server._DeepLagoon.Performance;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    private sealed record SnapshotClone(EntityUid Map, IReadOnlyCollection<EntityUid> Entities);
    private readonly Dictionary<EntityUid, SnapshotClone> _snapshotClones = new();
    private readonly List<MapLoaderSystem.IncrementalGridLoad> _cancelledSnapshotParsers = new();

    private void UpdateSnapshotCloneWorkers()
    {
        if (_cancelledSnapshotParsers.Count > 0)
            _cancelledSnapshotParsers.RemoveAll(static load => !load.IsReading);
    }

    private IEnumerable<EntityUid?> LoadSnapshotCloneSteps(string data, bool cooperative)
    {
        // Keep the explicit synchronous inspection/export API synchronous.
        if (!cooperative)
        {
            yield return LoadSnapshot(data, connectDevices: false, trackEntities: true);
            yield break;
        }
        // Cancellation cannot preempt a YAML parser. Retain its one slot until
        // completion, rather than starting another large parse after each retry.
        UpdateSnapshotCloneWorkers();
        while (_cancelledSnapshotParsers.Count > 0)
        {
            yield return null;
            UpdateSnapshotCloneWorkers();
        }
        var map = _map.CreateMap(out var id, runMapInit: false);
        _map.SetPaused(id, true);
        EnsureComp<ParkingStagingSnapshotComponent>(map);
        EnsureComp<Content.Shared._DeepLagoon.Apartments.ApartmentIsolationComponent>(map);
        MapLoaderSystem.IncrementalGridLoad? load = null;
        var published = false;
        try
        {
            load = _loader.BeginIncrementalGridLoad(id, () => new StringReader(data),
                new DeserializationOptions { LogInvalidEntities = false, StoreYamlUids = true }, allowPostMapInit: true);
            var began = Stopwatch.GetTimestamp();
            var steps = 0;
            while (load.MoveNext())
            {
                if (++steps < SnapshotEntitiesPerStep &&
                    Stopwatch.GetElapsedTime(began).TotalMilliseconds < SnapshotStepBudgetMilliseconds) continue;
                yield return null;
                began = Stopwatch.GetTimestamp(); steps = 0;
            }
            if (load.Grid is not { } grid) throw new InvalidDataException("Не удалось загрузить проверочную копию шаттла.");
            EnsureComp<ParkingStagingSnapshotComponent>(grid.Owner);
            foreach (var _ in RestoreSnapshotEquipmentSteps(grid.Owner, connectDevices: false))
            {
                if (++steps < SnapshotEntitiesPerStep &&
                    Stopwatch.GetElapsedTime(began).TotalMilliseconds < SnapshotStepBudgetMilliseconds) continue;
                yield return null;
                began = Stopwatch.GetTimestamp(); steps = 0;
            }
            _snapshotClones.Add(grid.Owner, new(map, load.Entities));
            published = true;
            yield return grid.Owner;
        }
        finally
        {
            if (!published)
            {
                if (load?.IsReading == true) _cancelledSnapshotParsers.Add(load);
                EntityManager.System<StagedMapDeletionSystem>().Queue(map);
                if (load != null) _storedPreviewGarbage.Enqueue(load.Entities.GetEnumerator());
            }
            load?.Dispose();
        }
    }

    private void RetireSnapshotClone(EntityUid grid)
    {
        if (!_snapshotClones.Remove(grid, out var clone))
        {
            if (Exists(grid)) Del(grid);
            return;
        }
        EntityManager.System<StagedMapDeletionSystem>().Queue(clone.Map);
        _storedPreviewGarbage.Enqueue(clone.Entities.GetEnumerator());
    }
}
