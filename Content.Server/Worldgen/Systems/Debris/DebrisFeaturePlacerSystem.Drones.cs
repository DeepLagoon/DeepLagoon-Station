using System.Numerics;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.Performance;
using Content.Server._DeepLagoon.Reconstruction;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Server._DeepLagoon.SpaceEnvironment;
using Content.Server.Shuttles.Components;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.Ghost;
using Content.Shared.Mobs.Systems;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Location = Content.Server.Worldgen.Systems.Debris.WorldgenDronePopulation.Location;

namespace Content.Server.Worldgen.Systems.Debris;

public sealed partial class DebrisFeaturePlacerSystem
{
    private readonly record struct Placement(EntityUid Controller, EntityUid Map, Vector2 Point);
    private readonly record struct DeferredDrone(Placement Slot, Vector2 Position, string Prototype);
    private readonly Dictionary<EntityUid, List<DeferredDrone>> _waitingDrones = new();
    private readonly List<DeferredDrone> _readyDrones = new();
    private readonly WorldgenDronePopulation _population = new();
    private readonly HashSet<EntityUid> _retireDrones = new();
    private Placement? _placement;

    internal bool PlacingWorldFeature => _placement.HasValue;

    // MapInit resolves the whole spawner chain synchronously. Restrict admission to that call.
    private EntityUid SpawnWorldFeature(EntityUid controller, Vector2 point, EntityCoordinates coordinates, string prototype)
    {
        var previous = _placement;
        _placement = HasComp<WorldgenDronePopulationComponent>(coordinates.EntityId)
            ? new Placement(controller, coordinates.EntityId, point)
            : null;
        try
        {
            return SpawnAttachedTo(prototype, coordinates);
        }
        finally
        {
            _placement = previous;
        }
    }

    internal void RegisterWorldDrone(NpcDroneCleanupComponent drone)
    {
        drone.WorldGenerated = true;
        drone.SpawnTick = _clock.CurTick;
    }

    internal bool AdmitDrone(EntityUid marker, TransformComponent transform)
    {
        if (_placement is not { } slot || transform.MapUid != slot.Map)
            return false;

        // A table can emit multiple independent grids within a single tick.
        CollectDronePopulation(admitting: true);
        var position = _xformSys.GetWorldPosition(transform);
        var location = new Location(slot.Map, position);
        if (_population.InRange(location))
            return _population.CanSpawn(location);

        // Only distance defers a roll. Keep the concrete marker and any random offset.
        if (Prototype(marker) is { } prototype)
        {
            if (!_waitingDrones.TryGetValue(slot.Controller, out var waiting))
                _waitingDrones.Add(slot.Controller, waiting = new());
            waiting.Add(new DeferredDrone(slot, position, prototype.ID));
        }
        return false;
    }

    private Vector2 GridCenter(MapGridComponent grid, TransformComponent transform) =>
        Vector2.Transform(grid.LocalAABB.Center, _xformSys.GetWorldMatrix(transform));

    private void AddOccupiedShuttle(EntityUid? grid, bool piloted = false)
    {
        if (grid is not { } uid || !TryComp<ShuttleComponent>(uid, out var shuttle) || HasComp<GreenZoneComponent>(uid) ||
            !TryComp<MapGridComponent>(uid, out var hull) || TerminatingOrDeleted(uid) ||
            EntityManager.IsQueuedForDeletion(uid) || MetaData(uid).EntityPaused)
            return;

        // Every grid, even a rock, gets ShuttleComponent. Purchased vessels can also
        // have StationMemberComponent for late joins and after leaving parking.
        if (!HasComp<VesselComponent>(uid) && !EntityManager.System<AgeCleanupSystem>().HasShipClaim(uid))
        {
            if (HasComp<StationMemberComponent>(uid))
                return;
            if (!piloted && shuttle.AngularThrusters.Count == 0 &&
                !Array.Exists(shuttle.LinearThrusters, static direction => direction.Count > 0))
                return;
        }
        var transform = Transform(uid);
        if (transform.MapUid is { } map && HasComp<WorldgenDronePopulationComponent>(map) && uid != map)
            _population.AddShip(uid, new Location(map, GridCenter(hull, transform)));
    }

    private void CollectDronePopulation(bool admitting = false)
    {
        _population.Clear();
        var mobs = EntityManager.System<MobStateSystem>();
        var players = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (players.MoveNext(out var uid, out _, out var transform))
        {
            if (transform.MapUid is not { } map || !HasComp<WorldgenDronePopulationComponent>(map) ||
                HasComp<GhostComponent>(uid) || mobs.IsDead(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;
            _population.AddPlayer(new Location(map, _xformSys.GetWorldPosition(transform)));
            AddOccupiedShuttle(transform.GridUid);
        }

        var pilots = EntityQueryEnumerator<PilotComponent>();
        while (pilots.MoveNext(out var uid, out var pilot))
        {
            if (pilot.Console is not { } helm || !TryComp<ShuttleConsoleComponent>(helm, out var console) ||
                !console.SubscribedPilots.Contains(uid) || HasComp<GhostComponent>(uid) || mobs.IsDead(uid))
                continue;
            AddOccupiedShuttle(Transform(helm).GridUid, piloted: true);
        }

        var age = EntityManager.System<AgeCleanupSystem>();
        var deletion = EntityManager.System<StagedMapDeletionSystem>();
        var drones = EntityQueryEnumerator<NpcDroneCleanupComponent, MapGridComponent, TransformComponent>();
        while (drones.MoveNext(out var uid, out var drone, out var grid, out var transform))
        {
            if (!drone.WorldGenerated || transform.MapUid is not { } map ||
                !HasComp<WorldgenDronePopulationComponent>(map) || deletion.IsPending(uid) ||
                TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                !age.IsActiveWorldDrone(uid, drone, admitting))
                continue;
            _population.AddDrone(uid, new Location(map, GridCenter(grid, transform)));
        }
    }

    internal void UpdateDronePopulation()
    {
        if (Count<WorldgenDronePopulationComponent>() == 0 ||
            _waitingDrones.Count == 0 && Count<NpcDroneCleanupComponent>() == 0)
            return;
        CollectDronePopulation();
        RetireDistantOrExcessDrones();

        // Detach ready rolls before invoking any spawner. A full limit consumes the attempt.
        _readyDrones.Clear();
        foreach (var (controller, waiting) in _waitingDrones)
        {
            if (!HasComp<LoadedChunkComponent>(controller) ||
                !TryComp<WorldChunkComponent>(controller, out var chunk) ||
                !TryComp<MapComponent>(chunk.Map, out var map))
            {
                _waitingDrones.Remove(controller);
                continue;
            }
            if (map.MapPaused)
                continue;
            for (var i = waiting.Count - 1; i >= 0; i--)
            {
                var request = waiting[i];
                if (!_population.InRange(new Location(request.Slot.Map, request.Position)))
                    continue;
                if (EntityManager.System<SpaceChunkSystem>().DeferWorldgen(controller))
                    break;
                waiting.RemoveAt(i);
                _readyDrones.Add(request);
            }
            if (waiting.Count == 0)
                _waitingDrones.Remove(controller);
        }
        foreach (var request in _readyDrones)
        {
            var (controller, map, point) = request.Slot;
            if (!TryComp<DebrisFeaturePlacerControllerComponent>(controller, out var placer) ||
                !HasComp<LoadedChunkComponent>(controller) || placer.OwnedDebris.ContainsKey(point) ||
                !TryComp<MapComponent>(map, out var world) ||
                HasCollisions(world.MapId, Box2.UnitCentered.Enlarged(placer.SafetyZoneRadius).Translated(request.Position)))
                continue;
            SpawnDebris(controller, placer, point, new EntityCoordinates(map, request.Position), request.Prototype);
        }
    }

    private void RetireDistantOrExcessDrones()
    {
        var remaining = _population.Drones.Count;
        _retireDrones.Clear();
        foreach (var drone in _population.Drones)
            if (drone.OutOfRange || remaining > WorldgenDronePopulation.GlobalLimit)
                _retireDrones.Add(drone.Id);
        if (_retireDrones.Count == 0)
            return;

        var deletion = EntityManager.System<StagedMapDeletionSystem>();
        deletion.ExcludeProtectedRetirementRoots(_retireDrones);
        var age = EntityManager.System<AgeCleanupSystem>();
        _population.Drones.Sort(static (a, b) =>
        {
            var range = b.OutOfRange.CompareTo(a.OutOfRange);
            if (range != 0)
                return range;
            var distance = b.PlayerDistance.CompareTo(a.PlayerDistance);
            return distance != 0 ? distance : a.Id.CompareTo(b.Id);
        });
        foreach (var drone in _population.Drones)
        {
            if (!drone.OutOfRange && remaining <= WorldgenDronePopulation.GlobalLimit)
                break;
            var uid = drone.Id;
            if (!_retireDrones.Contains(uid) || !TryComp<NpcDroneCleanupComponent>(uid, out var component) ||
                !age.CanDespawnWorldDrone(uid, component))
                continue;

            // Leave play immediately. Dismantle large hulls off-map under the normal per-tick budget.
            if (TryComp<OwnedDebrisComponent>(uid, out var owner))
            {
                if (TryComp<DebrisFeaturePlacerControllerComponent>(owner.OwningController, out var placer))
                    ReleaseSlot(placer, owner.LastKey, uid);
                RemComp<OwnedDebrisComponent>(uid);
            }
            var stage = _mapManager.CreateMap(out var id, runMapInit: false);
            EnsureComp<ItemStagingComponent>(stage);
            _mapManager.SetPaused(id, true);
            _xformSys.SetCoordinates(uid, new EntityCoordinates(stage, Transform(uid).LocalPosition));
            deletion.Queue(stage);
            remaining--;
        }
    }
}
