using System.Numerics;
using Content.Shared._DeepLagoon.AI;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Vehicle.Components;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.AI;

/// <summary>
/// Runs physical supply convoys and the public bus. Vehicles are driven by faction NPCs along the
/// road graph, cargo is taken from one settlement stockpile and delivered to another, and a stuck
/// driver is nudged back onto the route instead of blocking traffic forever.
/// </summary>
public sealed partial class FactionConvoySystem : EntitySystem
{
    private const string CargoTruck = "DLFactionVehicleTruck";
    private const string EscortVehicle = "DLFactionVehicleArmored";

    [Dependency] private FactionAiConfigSystem _config = default!;
    [Dependency] private FactionRoadSystem _road = default!;
    [Dependency] private FactionPersistenceSystem _persistence = default!;
    [Dependency] private FactionRelationSystem _relations = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;

    private readonly Dictionary<MapId, TimeSpan> _nextDispatch = new();
    private readonly Dictionary<EntityUid, TimeSpan> _nextBusRoute = new();
    private TimeSpan _nextTick;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        if (now < _nextTick)
            return;

        _nextTick = now + TimeSpan.FromSeconds(1);

        TickConvoys(now);
        TryDispatchConvoys(now);
        TickBuses(now);
    }

    // --- Convoys ---------------------------------------------------------------------------

    private void TryDispatchConvoys(TimeSpan now)
    {
        var interval = TimeSpan.FromSeconds(MathF.Max(30f, _config.Config.ConvoyIntervalSeconds));
        var activeByMap = new Dictionary<MapId, int>();
        var query = EntityQueryEnumerator<FactionConvoyComponent, TransformComponent>();
        while (query.MoveNext(out _, out _, out var xform))
        {
            if (xform.MapID == MapId.Nullspace)
                continue;

            activeByMap[xform.MapID] = activeByMap.GetValueOrDefault(xform.MapID) + 1;
        }

        var zones = EntityQueryEnumerator<FactionWarZoneComponent, FactionWarZoneRuntimeComponent,
            TransformComponent>();
        while (zones.MoveNext(out var zoneUid, out var zone, out var runtime, out var xform))
        {
            if (xform.MapID == MapId.Nullspace || zone.ZoneType is FactionZoneType.Village or FactionZoneType.Ruin)
                continue;

            var mapId = xform.MapID;
            if (activeByMap.GetValueOrDefault(mapId) >= Math.Max(1, _config.Config.ConvoyMaxActivePerMap))
                continue;

            if (_nextDispatch.TryGetValue(mapId, out var next) && now < next)
                continue;

            if (runtime.Owner is not { } owner)
                continue;

            if (!HasSurplus(runtime) || FindDestination(zoneUid, runtime, owner) is not { } destination)
                continue;

            _nextDispatch[mapId] = now + interval;
            if (DispatchConvoy(zoneUid, runtime, destination, owner) is { } convoy)
                activeByMap[mapId] = activeByMap.GetValueOrDefault(mapId) + 1;
        }
    }

    private static bool HasSurplus(FactionWarZoneRuntimeComponent runtime)
    {
        return GetStock(runtime, "Wood") + GetStock(runtime, "Steel") +
               GetStock(runtime, "Food") + GetStock(runtime, "Ammo") >= 20;
    }

    private EntityUid? FindDestination(EntityUid origin, FactionWarZoneRuntimeComponent originRuntime,
        ProtoId<DLFactionPrototype> faction)
    {
        EntityUid? best = null;
        var bestDistance = float.MaxValue;

        var query = EntityQueryEnumerator<FactionWarZoneComponent, FactionWarZoneRuntimeComponent>();
        while (query.MoveNext(out var uid, out var zone, out var runtime))
        {
            if (uid == origin || runtime.Owner != faction || runtime.MapId != originRuntime.MapId ||
                zone.ZoneType is FactionZoneType.Village or FactionZoneType.Ruin)
            {
                continue;
            }

            var distance = Vector2.DistanceSquared(runtime.WorldPosition, originRuntime.WorldPosition);
            if (distance >= bestDistance || distance < 16f * 16f)
                continue;

            best = uid;
            bestDistance = distance;
        }

        return best;
    }

    /// <summary>Dispatches a convoy from a zone to its nearest friendly strongpoint.</summary>
    public EntityUid? DispatchFrom(EntityUid zoneUid, bool force = false)
    {
        if (!TryComp<FactionWarZoneComponent>(zoneUid, out var zone) ||
            !TryComp<FactionWarZoneRuntimeComponent>(zoneUid, out var runtime) ||
            runtime.Owner is not { } owner)
        {
            return null;
        }

        if (!force && !HasSurplus(runtime))
            return null;

        if (FindDestination(zoneUid, runtime, owner) is not { } destination)
            return null;

        return DispatchConvoy(zoneUid, runtime, destination, owner);
    }

    private EntityUid? DispatchConvoy(EntityUid originUid, FactionWarZoneRuntimeComponent origin,
        EntityUid destinationUid, ProtoId<DLFactionPrototype> faction)
    {
        if (!TryComp<FactionWarZoneRuntimeComponent>(destinationUid, out var destination) ||
            !TryComp<TransformComponent>(originUid, out var originXform))
        {
            return null;
        }

        var cargo = TakeCargo(origin);
        if (cargo.Count == 0)
            return null;

        var coords = _transform.ToCoordinates(new MapCoordinates(
            origin.WorldPosition + new Vector2(6f, 6f), origin.MapId));
        if (!coords.IsValid(EntityManager))
            return null;

        var truck = SpawnAtPosition(CargoTruck, coords);
        if (!TryComp<FactionVehicleComponent>(truck, out var vehicle))
        {
            QueueDel(truck);
            return null;
        }

        vehicle.HomeZone = null;
        vehicle.Role = FactionVehicleRole.Truck;
        vehicle.Faction = faction;
        vehicle.Fuel = MathF.Max(vehicle.Fuel, vehicle.MaxFuel * 0.75f);
        vehicle.LicensePlate = $"DL-{_random.Next(100, 999):D3}";

        var convoy = AddComp<FactionConvoyComponent>(truck);
        convoy.Id = $"CV-{originUid.Id}-{_timing.CurTime.Ticks}";
        convoy.OriginZone = originUid;
        convoy.DestinationZone = destinationUid;
        convoy.CargoVehicle = truck;
        convoy.LastPosition = origin.WorldPosition;
        convoy.StuckSince = _timing.CurTime;
        foreach (var (resource, amount) in cargo)
            convoy.Cargo[resource] = amount;

        var path = new List<Vector2>();
        _road.TryBuildPath(origin.MapId, origin.WorldPosition,
            destination.WorldPosition, path);
        convoy.Path.AddRange(path);
        convoy.PathIndex = 0;

        if (SpawnDriver(truck, faction, convoy.Owner, convoy: truck) is not { } driver)
        {
            QueueDel(truck);
            return null;
        }

        convoy.Drivers.Add(driver);

        if (_random.NextFloat() < Math.Clamp(_config.Config.ConvoyEscortChance, 0f, 1f))
        {
            var escortCoords = _transform.ToCoordinates(new MapCoordinates(
                origin.WorldPosition + new Vector2(4f, 9f), origin.MapId));
            var escort = SpawnAtPosition(EscortVehicle, escortCoords);
            var escortVehicle = EnsureComp<FactionVehicleComponent>(escort);
            escortVehicle.HomeZone = null;
            escortVehicle.Role = FactionVehicleRole.Armored;
            escortVehicle.Faction = faction;
            escortVehicle.Fuel = MathF.Max(escortVehicle.Fuel, escortVehicle.MaxFuel * 0.75f);
            convoy.EscortVehicles.Add(escort);

            if (SpawnDriver(escort, faction, convoy.Owner, convoy: truck) is { } escortDriver)
                convoy.Drivers.Add(escortDriver);

            // A gunner rides in the back and fights from the moving vehicle.
            SpawnGunner(escort, faction);
        }

        FactionPersistenceSystem.AddRecentEvent(origin,
            $"convoy {convoy.Id} dispatched to {ToPrettyString(destinationUid)}");
        Log.Info($"Convoy {convoy.Id} dispatched from {ToPrettyString(originUid)} to {ToPrettyString(destinationUid)}.");
        return truck;
    }

    private Dictionary<string, int> TakeCargo(FactionWarZoneRuntimeComponent runtime)
    {
        var cargo = new Dictionary<string, int>();
        var left = Math.Max(1, _config.Config.ConvoyCargoUnits);
        foreach (var resource in new[] { "Wood", "Steel", "Food", "Ammo" })
        {
            if (left <= 0)
                break;

            var available = GetStock(runtime, resource);
            if (available <= 4)
                continue;

            var take = Math.Min(left, available - 4);
            if (take <= 0)
                continue;

            runtime.Stockpile[resource] = available - take;
            cargo[resource] = take;
            left -= take;
        }

        return cargo;
    }

    private void TickConvoys(TimeSpan now)
    {
        var query = EntityQueryEnumerator<FactionConvoyComponent>();
        while (query.MoveNext(out var uid, out var convoy))
        {
            if (TerminatingOrDeleted(uid))
                continue;

            if (convoy.Delivered || convoy.Lost)
            {
                if (now >= convoy.DeleteAt)
                    CleanupConvoy(uid, convoy);
                continue;
            }

            if (!convoy.CargoVehicle.Valid || TerminatingOrDeleted(convoy.CargoVehicle) ||
                !TryComp<TransformComponent>(convoy.CargoVehicle, out var cargoXform))
            {
                LoseConvoy(convoy);
                continue;
            }

            if (!TryComp<FactionWarZoneRuntimeComponent>(convoy.DestinationZone, out var destination) ||
                !TryComp<FactionWarZoneComponent>(convoy.OriginZone, out _) ||
                destination.Owner != GetFaction(convoy))
            {
                LoseConvoy(convoy);
                continue;
            }

            var position = _transform.GetWorldPosition(cargoXform);
            var distance = Vector2.Distance(position, destination.WorldPosition);
            var tolerance = MathF.Max(2f, _config.Config.ConvoyWaypointTolerance);

            if (distance <= tolerance)
            {
                Deliver(convoy, destination);
                continue;
            }

            AdvancePath(convoy, position, tolerance);
            if (convoy.Path.Count == 0)
            {
                LoseConvoy(convoy);
                continue;
            }

            var target = convoy.Path[Math.Clamp(convoy.PathIndex, 0, convoy.Path.Count - 1)];
            var speed = _config.Config.ConvoySpeed;
            if (_road.TryGetSpeedLimit(cargoXform.MapID, position, speed, out var limit))
                speed = MathF.Min(speed, limit);

            if (now < convoy.ReverseUntil)
                Reverse(convoy.CargoVehicle, target, speed * 0.6f);
            else
                Drive(convoy.CargoVehicle, target, speed, 0.5f);

            foreach (var escort in convoy.EscortVehicles)
            {
                if (!escort.Valid || TerminatingOrDeleted(escort))
                    continue;

                Drive(escort, position + new Vector2(-2f, 2f), speed, 0.5f);

                if (!TryComp<TransformComponent>(escort, out var escortXform))
                    continue;

                if (Vector2.Distance(_transform.GetWorldPosition(escortXform), position) > 35f)
                    _transform.SetWorldPosition(escort, position + new Vector2(-2f, 2f));
            }

            CheckStuck(convoy, position, target, now);
        }
    }

    private void CheckStuck(FactionConvoyComponent convoy, Vector2 position, Vector2 target, TimeSpan now)
    {
        if (convoy.StuckSince == TimeSpan.Zero)
        {
            convoy.StuckSince = now;
            convoy.LastPosition = position;
            return;
        }

        var elapsed = now - convoy.StuckSince;
        var moved = Vector2.Distance(position, convoy.LastPosition);
        var window = TimeSpan.FromSeconds(MathF.Max(2f, _config.Config.ConvoyStuckSeconds));

        // Progress means the window resets; 1.5 m in the configured window is the threshold the
        // design document uses to tell "slow traffic" from "wedged against geometry".
        if (moved >= 1.5f)
        {
            convoy.StuckSince = now;
            convoy.LastPosition = position;
            convoy.RecoveryAttempted = false;
            return;
        }

        if (elapsed < window || now < convoy.ReverseUntil)
            return;

        if (!convoy.RecoveryAttempted)
        {
            // First failure: back away for two seconds and try to correct the heading.
            convoy.RecoveryAttempted = true;
            convoy.ReverseUntil = now + TimeSpan.FromSeconds(2);
            convoy.StuckSince = now;
            convoy.LastPosition = position;
            Log.Debug($"Convoy {convoy.Id} is stuck and is reversing.");
            return;
        }

        // Still stuck after reversing. Put the truck on the next waypoint instead of letting it
        // block the road for the rest of the round.
        var recovery = convoy.Path.Count > 0
            ? convoy.Path[Math.Clamp(convoy.PathIndex, 0, convoy.Path.Count - 1)]
            : target;
        _transform.SetWorldPosition(convoy.CargoVehicle, recovery);
        convoy.StuckSince = now + window;
        convoy.LastPosition = recovery;
        convoy.RecoveryAttempted = false;
        Log.Debug($"Convoy {convoy.Id} was stuck and was moved to {recovery}.");
    }

    private void AdvancePath(FactionConvoyComponent convoy, Vector2 position, float tolerance)
    {
        while (convoy.PathIndex < convoy.Path.Count - 1 &&
               Vector2.Distance(position, convoy.Path[convoy.PathIndex]) <= tolerance)
        {
            convoy.PathIndex++;
        }
    }

    private void Deliver(FactionConvoyComponent convoy, FactionWarZoneRuntimeComponent destination)
    {
        convoy.Delivered = true;
        convoy.DeleteAt = _timing.CurTime + TimeSpan.FromSeconds(8);

        foreach (var (resource, amount) in convoy.Cargo)
            destination.Stockpile[resource] = GetStock(destination, resource) + amount;

        if (TryComp<FactionWarZoneRuntimeComponent>(convoy.OriginZone, out var origin))
        {
            FactionPersistenceSystem.AddRecentEvent(origin,
                $"convoy {convoy.Id} delivered {TotalCargo(convoy)} units");
        }

        FactionPersistenceSystem.AddRecentEvent(destination,
            $"convoy {convoy.Id} arrived ({TotalCargo(convoy)} units)");
        Log.Info($"Convoy {convoy.Id} delivered {TotalCargo(convoy)} units to {ToPrettyString(convoy.DestinationZone)}.");
    }

    private void LoseConvoy(FactionConvoyComponent convoy)
    {
        if (convoy.Lost)
            return;

        convoy.Lost = true;
        convoy.DeleteAt = _timing.CurTime + TimeSpan.FromSeconds(3);
        if (TryComp<FactionWarZoneRuntimeComponent>(convoy.OriginZone, out var origin))
            FactionPersistenceSystem.AddRecentEvent(origin, $"convoy {convoy.Id} lost en route");

        Log.Info($"Convoy {convoy.Id} was lost before reaching its destination.");
    }

    private void CleanupConvoy(EntityUid uid, FactionConvoyComponent convoy)
    {
        foreach (var escort in convoy.EscortVehicles)
        {
            if (escort.Valid && !TerminatingOrDeleted(escort))
                QueueDel(escort);
        }

        convoy.EscortVehicles.Clear();

        foreach (var driver in convoy.Drivers)
        {
            if (driver.Valid && !TerminatingOrDeleted(driver))
                QueueDel(driver);
        }

        convoy.Drivers.Clear();

        if (convoy.CargoVehicle.Valid && !TerminatingOrDeleted(convoy.CargoVehicle))
            QueueDel(convoy.CargoVehicle);

        if (!TerminatingOrDeleted(uid))
            QueueDel(uid);
    }

    private static int TotalCargo(FactionConvoyComponent convoy)
    {
        var total = 0;
        foreach (var amount in convoy.Cargo.Values)
            total += amount;

        return total;
    }

    private ProtoId<DLFactionPrototype>? GetFaction(FactionConvoyComponent convoy)
    {
        return TryComp<FactionVehicleComponent>(convoy.CargoVehicle, out var vehicle)
            ? (ProtoId<DLFactionPrototype>?) vehicle.Faction
            : null;
    }

    // --- NPC crews -------------------------------------------------------------------------

    private EntityUid? SpawnDriver(EntityUid vehicle, ProtoId<DLFactionPrototype> factionId,
        EntityUid? zone, EntityUid convoy)
    {
        if (SpawnCrew(vehicle, factionId, zone) is not { } driver)
            return null;

        EnsureComp<FactionDriverComponent>(driver).Vehicle = vehicle;
        EnsureComp<FactionDriverComponent>(driver).Convoy = convoy;

        if (!TryComp<TransformComponent>(vehicle, out var vehicleXform))
        {
            QueueDel(driver);
            return null;
        }

        if (!_buckle.TryBuckle(driver, driver, vehicle, popup: false))
        {
            QueueDel(driver);
            return null;
        }

        _transform.SetCoordinates(driver, vehicleXform.Coordinates);
        return driver;
    }

    private EntityUid? SpawnGunner(EntityUid vehicle, ProtoId<DLFactionPrototype> factionId)
    {
        if (SpawnCrew(vehicle, factionId, null) is not { } gunner)
            return null;

        if (!_buckle.TryBuckle(gunner, gunner, vehicle, popup: false))
        {
            QueueDel(gunner);
            return null;
        }

        return gunner;
    }

    private EntityUid? SpawnCrew(EntityUid vehicle, ProtoId<DLFactionPrototype> factionId, EntityUid? zone)
    {
        if (!TryComp<TransformComponent>(vehicle, out var xform) ||
            !_prototypes.TryIndex(factionId, out DLFactionPrototype? faction))
        {
            return null;
        }

        var prototype = faction.DefaultNpcPrototype;
        if (prototype == null && faction.NpcVariants.Count > 0)
            prototype = faction.NpcVariants[0];

        if (prototype is not { } npcProto || !_prototypes.HasIndex<EntityPrototype>(npcProto))
            return null;

        var npc = SpawnAtPosition(npcProto, xform.Coordinates);
        var component = EnsureComp<FactionNpcComponent>(npc);
        component.Role = FactionNpcRole.Guard;
        component.CheckDocuments = false;

        var runtime = EnsureComp<FactionNpcRuntimeComponent>(npc);
        runtime.Home = xform.Coordinates;
        runtime.HomeInitialized = true;
        runtime.HomeZone = zone;

        return npc;
    }

    // --- Bus -------------------------------------------------------------------------------

    private void TickBuses(TimeSpan now)
    {
        var buses = EntityQueryEnumerator<FactionVehicleComponent, FactionBusRouteComponent, TransformComponent>();
        while (buses.MoveNext(out var uid, out var vehicle, out var route, out var xform))
        {
            if (vehicle.RentedBy != null || vehicle.Hijacked)
            {
                ReleaseBus(uid, route);
                continue;
            }

            if (route.Path.Count == 0 || route.PathIndex >= route.Path.Count)
            {
                if (!route.Waiting)
                {
                    route.Waiting = true;
                    route.NextDepart = now + TimeSpan.FromSeconds(MathF.Max(5f, _config.Config.BusStopSeconds));
                }

                _physics.SetLinearVelocity(uid, Vector2.Zero);
                if (now < route.NextDepart)
                    continue;

                route.Waiting = false;
                route.StopIndex = (route.StopIndex + 1) % Math.Max(1, route.Stops.Count);
                BuildBusLeg(uid, route, route.Stops[route.StopIndex]);
                continue;
            }

            var position = _transform.GetWorldPosition(xform);
            var target = route.Path[route.PathIndex];
            var tolerance = MathF.Max(2f, _config.Config.ConvoyWaypointTolerance);

            if (Vector2.Distance(position, target) <= tolerance)
            {
                route.PathIndex++;
                if (route.PathIndex >= route.Path.Count)
                    _physics.SetLinearVelocity(uid, Vector2.Zero);

                continue;
            }

            var speed = _config.Config.BusTravelSpeed;
            if (_road.TryGetSpeedLimit(xform.MapID, position, speed, out var limit))
                speed = MathF.Min(speed, limit);

            if (now < route.ReverseUntil)
                Reverse(uid, target, speed * 0.6f);
            else
                Drive(uid, target, speed, 0.5f);

            if (route.StuckSince == TimeSpan.Zero)
            {
                route.StuckSince = now;
                route.LastPosition = position;
            }
            else if (Vector2.Distance(position, route.LastPosition) >= 1.5f)
            {
                route.StuckSince = now;
                route.LastPosition = position;
                route.RecoveryAttempted = false;
            }
            else if (now - route.StuckSince >
                     TimeSpan.FromSeconds(MathF.Max(2f, _config.Config.ConvoyStuckSeconds)) &&
                     now >= route.ReverseUntil)
            {
                if (!route.RecoveryAttempted)
                {
                    route.RecoveryAttempted = true;
                    route.ReverseUntil = now + TimeSpan.FromSeconds(2);
                    route.StuckSince = now;
                    route.LastPosition = position;
                }
                else
                {
                    _transform.SetWorldPosition(uid, target);
                    route.StuckSince = now;
                    route.LastPosition = target;
                    route.RecoveryAttempted = false;
                }
            }
        }

        TryStartBusRoutes(now);
    }

    private void TryStartBusRoutes(TimeSpan now)
    {
        var buses = EntityQueryEnumerator<FactionVehicleComponent, TransformComponent>();
        while (buses.MoveNext(out var uid, out var vehicle, out var xform))
        {
            if (vehicle.Role != FactionVehicleRole.Bus || vehicle.HomeZone is not { } zoneUid ||
                HasComp<FactionBusRouteComponent>(uid) || vehicle.RentedBy != null || vehicle.Hijacked)
            {
                continue;
            }

            if (_nextBusRoute.TryGetValue(zoneUid, out var next) && now < next)
                continue;

            if (!TryComp<FactionWarZoneRuntimeComponent>(zoneUid, out var zone))
                continue;

            if (zone.Owner is not { } owner)
                continue;

            var stops = _road.GetBusStops(xform.MapID, zone.WorldPosition, _config.Config.BusRouteRadius,
                owner);
            if (stops.Count < 2)
                continue;

            _nextBusRoute[zoneUid] = now + TimeSpan.FromSeconds(MathF.Max(30f, _config.Config.BusRouteIntervalSeconds));

            var driver = SpawnDriver(uid, owner, zoneUid, EntityUid.Invalid);
            if (driver == null)
                continue;

            var route = AddComp<FactionBusRouteComponent>(uid);
            route.HomeZone = zoneUid;
            route.Driver = driver;
            route.Stops.AddRange(stops);
            route.LastPosition = zone.WorldPosition;
            route.StopIndex = FindNearestStop(route.Stops, zone.WorldPosition);
            BuildBusLeg(uid, route, route.Stops[route.StopIndex]);

            FactionPersistenceSystem.AddRecentEvent(zone, "public bus started its route");
            Log.Info($"Bus route started at {ToPrettyString(zoneUid)} with {stops.Count} stops.");
        }
    }

    private static int FindNearestStop(List<Vector2> stops, Vector2 point)
    {
        var best = 0;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < stops.Count; i++)
        {
            var distance = Vector2.DistanceSquared(stops[i], point);
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            best = i;
        }

        return best;
    }

    private void BuildBusLeg(EntityUid bus, FactionBusRouteComponent route, Vector2 stop)
    {
        route.Path.Clear();
        route.PathIndex = 0;
        route.StuckSince = TimeSpan.Zero;
        route.ReverseUntil = TimeSpan.Zero;
        route.RecoveryAttempted = false;

        if (!TryComp<TransformComponent>(bus, out var xform))
            return;

        route.Path.Add(stop);
        _road.TryBuildPath(xform.MapID, _transform.GetWorldPosition(xform), stop, route.Path);
    }

    private void ReleaseBus(EntityUid bus, FactionBusRouteComponent route)
    {
        if (route.Driver is { } driver && driver.Valid && !TerminatingOrDeleted(driver))
            QueueDel(driver);

        if (!TerminatingOrDeleted(bus))
            RemComp<FactionBusRouteComponent>(bus);
    }

    // --- Movement --------------------------------------------------------------------------

    private void Drive(EntityUid vehicle, Vector2 target, float speed, float slowdown)
    {
        if (!TryComp<TransformComponent>(vehicle, out var xform) ||
            !TryComp<PhysicsComponent>(vehicle, out var body))
        {
            return;
        }

        var position = _transform.GetWorldPosition(xform);
        var delta = target - position;
        var distance = delta.Length();
        if (distance <= MathF.Max(0.2f, slowdown))
        {
            _physics.SetLinearVelocity(vehicle, Vector2.Zero, body: body);
            return;
        }

        var direction = delta / distance;
        var desired = MathF.Min(MathF.Max(0.5f, speed), distance * 2f);

        // Gentle braking for people, allies and other vehicles in the eight metres ahead. Only
        // mobs and vehicles are considered so roadside walls do not make the convoy crawl.
        var ray = new CollisionRay(position, direction,
            (int) (CollisionGroup.MobMask | CollisionGroup.Vehicle));
        foreach (var hit in _physics.IntersectRay(xform.MapID, ray, 8f, vehicle, returnOnFirstHit: false))
        {
            if (hit.HitEntity == vehicle)
                continue;

            if (!HasComp<MobStateComponent>(hit.HitEntity) &&
                !HasComp<FactionVehicleComponent>(hit.HitEntity))
            {
                continue;
            }

            desired = MathF.Min(desired, 1.2f);
            break;
        }

        _physics.SetLinearVelocity(vehicle, direction * desired, body: body);
        _transform.SetWorldRotation(vehicle, direction.ToAngle());
    }

    /// <summary>Backs a wedged vehicle away from the obstacle for the recovery window.</summary>
    private void Reverse(EntityUid vehicle, Vector2 target, float speed)
    {
        if (!TryComp<TransformComponent>(vehicle, out var xform) ||
            !TryComp<PhysicsComponent>(vehicle, out var body))
        {
            return;
        }

        var position = _transform.GetWorldPosition(xform);
        var delta = position - target;
        var distance = delta.Length();
        if (distance < 0.1f)
            return;

        _physics.SetLinearVelocity(vehicle, delta / distance * MathF.Max(0.5f, speed), body: body);
    }

    // --- Helpers ---------------------------------------------------------------------------

    private static int GetStock(FactionWarZoneRuntimeComponent runtime, string resource)
    {
        return runtime.Stockpile.GetValueOrDefault(resource);
    }
}
