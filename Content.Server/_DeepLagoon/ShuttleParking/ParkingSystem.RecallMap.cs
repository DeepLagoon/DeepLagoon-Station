using System.Linq;
using System.Numerics;
using System.IO;
using Content.Server.Shuttles.Systems;
using Content.Shared._DeepLagoon.ShuttleParking;
using Content.Shared.Pinpointer;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    private sealed record StorageRecallRequest(Guid Owner, EntityUid Card, Guid Slot);
    private readonly Dictionary<(EntityUid Console, EntityUid Actor), StorageRecallRequest> _storageRecallRequests = new();

    private void SelectStorageRecall(Context context, Guid slot)
    {
        var stored = _store.Slot(context.Session.UserId.UserId, slot);
        if (stored.Ship == null || stored.Phase is not ("stored" or "redeeming"))
            throw new InvalidOperationException("Шаттл недоступен.");
        _storageRecallRequests[(context.Console, context.Actor)] = new(context.Session.UserId.UserId, context.Card, slot);
    }

    private void PublishStorageRecallMap(Context context, ParkingUpdate state)
    {
        var key = (context.Console, context.Actor);
        if (!_storageRecallRequests.TryGetValue(key, out var request)) return;
        if (request.Owner != context.Session.UserId.UserId || request.Card != context.Card
            || !state.Places.Any(place => place.Id == request.Slot && place.ShipName.Length > 0))
        {
            _storageRecallRequests.Remove(key);
            return;
        }
        try
        {
            var stored = _store.Slot(request.Owner, request.Slot).Ship!;
            state.StorageRecallMap = BuildStoredRecallMap(context.Console, stored, request.Owner);
            state.StorageRecallSlot = request.Slot;
        }
        catch (Exception e)
        {
            _storageRecallRequests.Remove(key);
            state.Message = "Не удалось построить предпросмотр шаттла. Сохранение и оплата не изменены.";
            Log.Error($"Stored parking preview failed for {request.Owner}, slot {request.Slot}: {e}");
        }
    }

    private ParkingRecallMap? BuildStoredRecallMap(EntityUid console, StoredShuttle stored, Guid owner)
    {
        if (stored.Version != 1 || stored.Grid.Length > 32_000_000 || ParkingStore.Hash(stored.Grid) != stored.Checksum)
            throw new InvalidDataException("Снимок повреждён; сохранение оставлено для восстановления.");
        // Use the real saved hull and docking solver, including custom-built ships.
        // The clone stays on the paused isolation map and is removed synchronously;
        // previewing never starts redemption, binds a deed or changes payment state.
        var grid = LoadSnapshot(stored.Grid, connectDevices: false);
        try
        {
            var restored = Comp<ParkingShuttleComponent>(grid);
            if (restored.Identity != stored.Identity || restored.OwnerAccount != owner)
                throw new InvalidDataException("Метаданные снимка не совпадают с сохранением.");
            return BuildRecallMap(console, grid);
        }
        finally
        {
            if (Exists(grid)) Del(grid);
        }
    }

    private ParkingRecallMap? BuildRecallMap(EntityUid console, EntityUid ship)
    {
        var consoleTransform = Transform(console);
        if (consoleTransform.GridUid is not { } reference || _stations.GetOwningStation(console, consoleTransform) is not { } station
            || !TryComp<StationDataComponent>(station, out var stationData)
            || !TryComp<FixturesComponent>(ship, out var shipFixtures))
            return null;

        var stationHull = new List<Vector2[]>();
        var ports = new List<ParkingRecallPort>();
        var shipHull = SharedNavMapSystem.GetFloorPolygons(shipFixtures).ToList();
        var shipDocks = _docking.GetDocks(ship).Where(dock => Transform(dock.Owner).Anchored).ToList();
        var referenceInverse = _transform.GetInvWorldMatrix(reference);
        var referenceAngle = _transform.GetWorldRotation(reference);
        var shownGrids = new HashSet<EntityUid>();
        var obstructions = new HashSet<EntityUid>();
        var portObstructions = new HashSet<EntityUid>();

        foreach (var grid in stationData.Grids)
        {
            if (TerminatingOrDeleted(grid) || !HasComp<MapGridComponent>(grid) || Transform(grid).MapUid != consoleTransform.MapUid
                || !TryComp<FixturesComponent>(grid, out var stationFixtures))
                continue;

            var gridToMap = _transform.GetWorldMatrix(grid) * referenceInverse;
            var gridAngle = _transform.GetWorldRotation(grid) - referenceAngle;
            AddHull(stationFixtures, gridToMap);
            shownGrids.Add(grid);

            foreach (var dock in _docking.GetDocks(grid))
            {
                var dockTransform = Transform(dock.Owner);
                if (!dockTransform.Anchored || dockTransform.GridUid != grid)
                    continue;

                portObstructions.Clear();
                var config = SelectedDockConfig(ship, grid, dock.Owner, shipDocks, portObstructions);
                var status = dock.Comp.DockedWith != null ? ParkingPortStatus.Occupied
                    : config != null ? ParkingPortStatus.Fits : ParkingPortStatus.Blocked;
                if (status == ParkingPortStatus.Blocked)
                    obstructions.UnionWith(portObstructions);
                Vector2? shipOrigin = null;
                var shipAngle = Angle.Zero;
                if (config != null)
                {
                    shipOrigin = Vector2.Transform(config.Coordinates.Position, gridToMap);
                    shipAngle = (config.Angle + gridAngle).Reduced();
                }
                else if (shipDocks.Count > 0)
                {
                    // Draw the attempted pose even if the docking solver rejects it.
                    var candidate = shipDocks.FirstOrDefault(candidate => (candidate.Comp.DockType & dock.Comp.DockType) != 0);
                    if (!candidate.Owner.Valid)
                        candidate = shipDocks[0];
                    var pose = DockingSystem.GetDockingPose(Transform(candidate.Owner), dockTransform);
                    shipOrigin = Vector2.Transform(pose.Transform.Translation, gridToMap);
                    shipAngle = (pose.Angle + gridAngle).Reduced();
                }

                var netDock = GetNetEntity(dock.Owner);
                ports.Add(new(netDock, Name(dock.Owner) + " · " + netDock,
                    Vector2.Transform(dockTransform.LocalPosition, gridToMap), status, shipOrigin, shipAngle));
            }
        }

        foreach (var grid in obstructions)
        {
            if (shownGrids.Add(grid) && TryComp<FixturesComponent>(grid, out var fixtures))
                AddHull(fixtures, _transform.GetWorldMatrix(grid) * referenceInverse);
        }

        return new ParkingRecallMap(stationHull, shipHull, ports);

        void AddHull(FixturesComponent fixtures, Matrix3x2 gridToMap)
        {
            foreach (var polygon in SharedNavMapSystem.GetFloorPolygons(fixtures))
            {
                for (var i = 0; i < polygon.Length; i++)
                    polygon[i] = Vector2.Transform(polygon[i], gridToMap);
                stationHull.Add(polygon);
            }
        }
    }
}
