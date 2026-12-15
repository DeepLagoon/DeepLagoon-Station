using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class ProceduralBaseGeneratorSystem : EntitySystem
{
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;
    [Dependency] private readonly ITileDefinitionManager _tileDef = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly MetaDataSystem _meta = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ProceduralBaseGeneratorComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(EntityUid uid, ProceduralBaseGeneratorComponent comp, MapInitEvent args)
    {
        GenerateNow(uid);
    }

    /// <summary>
    /// Generates bases immediately. Used both on MapInit and by the
    /// spawnplanetfactions admin command (components added after map creation).
    /// </summary>
    public void GenerateNow(EntityUid mapUid, PlanetThreatLevel? threatOverride = null)
    {
        if (!TryComp<ProceduralBaseGeneratorComponent>(mapUid, out var comp) || comp.Generated)
            return;
        if (!HasComp<MapComponent>(mapUid))
            return;

        try
        {
            Generate(mapUid, comp, threatOverride ?? CompOrNull<PlanetDirectorComponent>(mapUid)?.ThreatLevel ?? PlanetThreatLevel.Peaceful1);
            comp.Generated = true;
            Dirty(mapUid, comp);
        }
        catch (Exception e)
        {
            Log.Error($"Planet base generation failed for {ToPrettyString(mapUid)}: {e}");
        }
    }

    private void Generate(EntityUid mapUid, ProceduralBaseGeneratorComponent config, PlanetThreatLevel threat)
    {
        var mapId = Comp<MapComponent>(mapUid).MapId;
        var grids = new List<Entity<MapGridComponent>>();
        var gridEnum = EntityQueryEnumerator<MapGridComponent, TransformComponent>();
        while (gridEnum.MoveNext(out var gUid, out var gComp, out var gXform)) { if (gXform.MapID == mapId) grids.Add((gUid, gComp)); }
        EntityUid gridUid;
        MapGridComponent grid;
        if (grids.Count > 0) { gridUid = grids[0].Owner; grid = grids[0].Comp; }
        else { var created = _maps.CreateGridEntity(mapId); gridUid = created.Owner; grid = created.Comp; }

        var isOmega = threat == PlanetThreatLevel.Omega10;
        var factions = ResolveFactions(config, threat);
        var origins = BuildOrigins(config, factions.Count, isOmega);
        var director = CompOrNull<PlanetDirectorComponent>(mapUid);
        director?.Factions.Clear();

        for (var i = 0; i < factions.Count; i++)
        {
            var factionId = factions[i];
            var origin = origins[i];
            var bounds = new Box2i(origin.X, origin.Y, origin.X + config.BaseSize.X, origin.Y + config.BaseSize.Y);
            var hq = SpawnHq(gridUid, config, bounds, factionId, threat);
            director?.Factions.Add(hq);

            var buildings = CompoundLayoutMath.GenerateCompoundLayout(bounds, _random, isOmega);
            var garageCenter = FindGarageCenter(buildings, bounds);
            var checkpoint = PerimeterDefenseMath.GenerateCheckpoint(bounds, garageCenter);
            var road = BuildRoadPath(garageCenter, checkpoint.RoadAnchorPoint, checkpoint.Side, bounds);
            var roadSet = new HashSet<Vector2i>(road);

            PaintBaseFloor(gridUid, grid, config, bounds, isOmega);
            SpawnBuildings(gridUid, config, buildings, factionId, isOmega);
            SpawnCheckpoint(gridUid, config, checkpoint, factionId, threat);

            if (threat >= PlanetThreatLevel.WarZone6)
            {
                var mines = PerimeterDefenseMath.GenerateMinefield(bounds, config.MineBeltDepth, roadSet, _random, config.MineDensity);
                foreach (var m in mines) SpawnProto(gridUid, config.MinePrototype, m, factionId);
            }

            SpawnWaypoints(gridUid, config, road, factionId);
            AssignVehicleRoutes(factionId, hq);

            if (isOmega)
            {
                SpawnOmegaRuins(gridUid, config, bounds);
                SpawnOmegaCorpses(gridUid, config, bounds);
            }
        }
    }

    private EntityUid SpawnHq(EntityUid gridUid, ProceduralBaseGeneratorComponent config, Box2i bounds, string factionId, PlanetThreatLevel threat)
    {
        var c = Center(bounds);
        var coords = new EntityCoordinates(gridUid, c.X + 0.5f, c.Y + 0.5f);
        var hasVisualHq = config.HeadquartersPrototype != null &&
                          !string.IsNullOrWhiteSpace(config.HeadquartersPrototype.Value.Id) &&
                          _proto.HasIndex<EntityPrototype>(config.HeadquartersPrototype.Value);
        var hq = hasVisualHq
            ? Spawn(config.HeadquartersPrototype!.Value, coords)
            : Spawn(null, coords);

        _meta.SetEntityName(hq, $"Faction HQ ({factionId})");
        var faction = EnsureComp<PlanetFactionComponent>(hq);
        faction.FactionId = factionId; faction.Callsign = "HQ"; faction.Headquarters = hq;

        EnsureComp<HqCommanderComponent>(hq);
        EnsureComp<HqAdaptationComponent>(hq);
        EnsureComp<BaseConstructionManagerComponent>(hq);

        var economy = EnsureComp<FactionEconomyComponent>(hq);
        foreach (var (resource, target) in config.StartingTargetStock)
        {
            economy.TargetStock[resource] = target;
            economy.Stock[resource] = Math.Max(0, target / 2);
            economy.MaxStock[resource] = target * 2;
            economy.BasePrices[resource] = resource == "Plasma" ? 12f : 4f;
            economy.BuyWhitelist.Add(resource);
        }

        var zone = EnsureComp<FactionBaseZoneComponent>(hq);
        zone.Tier = threat >= PlanetThreatLevel.WarZone8 ? 4
            : threat >= PlanetThreatLevel.WarZone6 ? 3
            : threat >= PlanetThreatLevel.Frontier3 ? 2
            : 1;

        var chatter = EnsureComp<FactionChatterComponent>(hq);
        chatter.ChatterProfile = "Default";

        var profile = EnsureComp<HqCommanderSpawnProfileComponent>(hq);
        if (_proto.TryIndex<PlanetaryFactionPrototype>(factionId, out var factionProto) &&
            factionProto.SoldierRoles.Count > 0)
            profile.SquadMemberPrototype = factionProto.SoldierRoles[0];

        var radio = EnsureComp<RadioOperatorComponent>(hq);
        radio.Headquarters = hq;

        if (threat >= PlanetThreatLevel.Frontier5)
            EnsureComp<BaseAntiAirComponent>(hq);

        SpawnSupportUnits(gridUid, config, hq, factionId, c);
        return hq;
    }

    private void SpawnSupportUnits(EntityUid gridUid, ProceduralBaseGeneratorComponent config, EntityUid hq, string factionId, Vector2i center)
    {
        var commander = Comp<HqCommanderComponent>(hq);

        var vehicleProto = CompOrNull<HqCommanderSpawnProfileComponent>(hq)?.DefaultVehiclePrototype;
        if (vehicleProto != null && _proto.HasIndex<EntityPrototype>(vehicleProto.Value))
        {
            var vehicle = Spawn(vehicleProto.Value, new EntityCoordinates(gridUid, center.X + 3.5f, center.Y + 3.5f));
            var vehicleComp = EnsureComp<AiVehicleComponent>(vehicle);
            vehicleComp.Commander = hq;
            vehicleComp.HomeBase = hq;
            vehicleComp.RouteId = $"{factionId}_main";
            vehicleComp.State = AiVehicleState.Idle;
            var vf = EnsureComp<PlanetFactionComponent>(vehicle);
            vf.FactionId = factionId;
            vf.Headquarters = hq;
            Dirty(vehicle, vehicleComp);
            commander.OwnedVehicles.Add(vehicle);
        }

        for (var i = 0; i < config.WorkerPrototypes.Count; i++)
        {
            var workerProto = config.WorkerPrototypes[i];
            if (string.IsNullOrWhiteSpace(workerProto.Id) || !_proto.HasIndex<EntityPrototype>(workerProto))
                continue;

            var coords = new EntityCoordinates(gridUid, center.X + 1.5f + i, center.Y + 0.5f);
            var worker = Spawn(workerProto, coords);
            var workerComp = EnsureComp<CivilianWorkerComponent>(worker);
            workerComp.HomeBase = hq;
            workerComp.Role = workerProto.Id.Contains("Engineer", StringComparison.OrdinalIgnoreCase)
                ? CivilianRole.Engineer
                : CivilianRole.Miner;
            var wf = EnsureComp<PlanetFactionComponent>(worker);
            wf.FactionId = factionId;
            wf.Headquarters = hq;
            Dirty(worker, workerComp);
        }

        Dirty(hq, commander);
    }

    private void AssignVehicleRoutes(string factionId, EntityUid hq)
    {
        if (!TryComp<HqCommanderComponent>(hq, out var commander))
            return;

        var waypoints = new List<(int Order, EntityUid Uid)>();
        var q = EntityQueryEnumerator<ConvoyWaypointComponent>();
        while (q.MoveNext(out var uid, out var wp))
        {
            if (wp.FactionId != factionId || wp.RouteId != $"{factionId}_main")
                continue;
            waypoints.Add((wp.Order, uid));
        }
        waypoints.Sort((a, b) => a.Order.CompareTo(b.Order));

        foreach (var vehicleUid in commander.OwnedVehicles)
        {
            if (!TryComp<AiVehicleComponent>(vehicleUid, out var vehicle))
                continue;
            vehicle.RouteWaypoints.Clear();
            foreach (var (_, wpUid) in waypoints)
                vehicle.RouteWaypoints.Add(wpUid);
            Dirty(vehicleUid, vehicle);
        }
    }

    private void PaintBaseFloor(EntityUid gridUid, MapGridComponent grid, ProceduralBaseGeneratorComponent config, Box2i bounds, bool isOmega)
    {
        if (!_tileDef.TryGetDefinition(config.BaseFloorTile, out var def))
            return;
        var tile = new Tile(def.TileId);
        var tiles = new List<(Vector2i, Tile)>();
        for (var x = bounds.Left - 1; x <= bounds.Right; x++)
        for (var y = bounds.Bottom - 1; y <= bounds.Top; y++)
        {
            if (isOmega && _random.Prob(config.RuinDestructionChance)) continue;
            tiles.Add((new Vector2i(x, y), tile));
        }
        _maps.SetTiles(gridUid, grid, tiles);
    }

    private void SpawnBuildings(EntityUid gridUid, ProceduralBaseGeneratorComponent config, List<GeneratedBuilding> buildings, string factionId, bool isOmega)
    {
        foreach (var b in buildings)
        {
            var bounds = b.OuterBounds;
            for (var x = bounds.Left; x < bounds.Right; x++)
            for (var y = bounds.Bottom; y < bounds.Top; y++)
            {
                var border = x == bounds.Left || x == bounds.Right - 1 || y == bounds.Bottom || y == bounds.Top - 1;
                if (!border) continue;
                var pos = new Vector2i(x, y);
                if (pos == b.DoorPosition) { SpawnProto(gridUid, config.DoorPrototype, pos, factionId); continue; }
                if (isOmega && _random.Prob(config.RuinDestructionChance))
                {
                    if (_random.Prob(config.RuinDebrisChance) && config.RuinDebrisPrototypes.Count > 0)
                        SpawnProto(gridUid, _random.Pick(config.RuinDebrisPrototypes), pos, null);
                    continue;
                }
                SpawnProto(gridUid, (isOmega && _random.Prob(0.35f)) ? config.RuinedWallPrototype : config.WallPrototype, pos, factionId);
            }

            var marker = Spawn(null, new EntityCoordinates(gridUid, Center(bounds).X + 0.5f, Center(bounds).Y + 0.5f));
            _meta.SetEntityName(marker, $"BuildingMarker:{b.Type}:{factionId}");
            var f = EnsureComp<PlanetFactionComponent>(marker); f.FactionId = factionId;
            var c = EnsureComp<ConstructionPhaseComponent>(marker); c.Phase = isOmega ? ConstructionPhase.Damaged : ConstructionPhase.Completed;
        }
    }

    private void SpawnCheckpoint(EntityUid gridUid, ProceduralBaseGeneratorComponent config, CheckpointBlueprint checkpoint, string factionId, PlanetThreatLevel threat)
    {
        var cp = Spawn(null, new EntityCoordinates(gridUid, Center(checkpoint.InspectionZone).X + 0.5f, Center(checkpoint.InspectionZone).Y + 0.5f));
        _meta.SetEntityName(cp, $"Checkpoint ({factionId})");
        var zone = EnsureComp<CheckpointZoneComponent>(cp);
        zone.FactionId = factionId;
        zone.StrictSearch = threat >= PlanetThreatLevel.Frontier3;
        zone.AllowUnarmedVisitors = threat <= PlanetThreatLevel.WarZone6;
        var f = EnsureComp<PlanetFactionComponent>(cp); f.FactionId = factionId;

        foreach (var gatePos in checkpoint.OuterGate.Concat(checkpoint.InnerGate))
        {
            var gate = SpawnProto(gridUid, config.GatePrototype, gatePos, factionId);
            if (gate != null) zone.ControlledDoors.Add(gate.Value);
        }
    }

    private void SpawnWaypoints(EntityUid gridUid, ProceduralBaseGeneratorComponent config, List<Vector2i> roadTiles, string factionId)
    {
        if (roadTiles.Count == 0 || !_proto.HasIndex<EntityPrototype>(config.WaypointPrototype)) return;
        for (var i = 0; i < roadTiles.Count; i += 6)
        {
            var wp = Spawn(config.WaypointPrototype, new EntityCoordinates(gridUid, roadTiles[i].X + 0.5f, roadTiles[i].Y + 0.5f));
            var c = EnsureComp<ConvoyWaypointComponent>(wp);
            c.RouteId = $"{factionId}_main"; c.Order = i / 6; c.FactionId = factionId; c.IsRallyPoint = i == 0 || i + 6 >= roadTiles.Count;
            var f = EnsureComp<PlanetFactionComponent>(wp); f.FactionId = factionId;
        }
    }

    private void SpawnOmegaRuins(EntityUid gridUid, ProceduralBaseGeneratorComponent config, Box2i baseBounds)
    {
        var outer = baseBounds.Enlarged(20);
        for (var i = 0; i < 120; i++)
        {
            var pos = new Vector2i(_random.Next(outer.Left, outer.Right), _random.Next(outer.Bottom, outer.Top));
            if (baseBounds.Contains(pos)) continue;
            if (_random.Prob(0.5f)) SpawnProto(gridUid, config.RuinedWallPrototype, pos, "Omega");
            if (_random.Prob(0.15f) && config.RuinDebrisPrototypes.Count > 0) SpawnProto(gridUid, _random.Pick(config.RuinDebrisPrototypes), pos, null);
        }
    }

    private void SpawnOmegaCorpses(EntityUid gridUid, ProceduralBaseGeneratorComponent config, Box2i baseBounds)
    {
        if (config.CorpsePrototypes.Count == 0) return;
        var area = baseBounds.Enlarged(18);
        for (var cluster = 0; cluster < config.OmegaCorpseClusters; cluster++)
        {
            var center = new Vector2i(_random.Next(area.Left, area.Right), _random.Next(area.Bottom, area.Top));
            var count = _random.Next(2, 7);
            for (var i = 0; i < count; i++)
            {
                var offset = new Vector2i(_random.Next(-config.OmegaCorpseClusterRadius, config.OmegaCorpseClusterRadius + 1), _random.Next(-config.OmegaCorpseClusterRadius, config.OmegaCorpseClusterRadius + 1));
                SpawnProto(gridUid, _random.Pick(config.CorpsePrototypes), center + offset, null);
            }
        }
    }

    private EntityUid? SpawnProto(EntityUid gridUid, EntProtoId? proto, Vector2i tile, string? factionId)
    {
        if (proto == null || string.IsNullOrWhiteSpace(proto.Value.Id) || !_proto.HasIndex<EntityPrototype>(proto.Value)) return null;
        var ent = Spawn(proto.Value, new EntityCoordinates(gridUid, tile.X + 0.5f, tile.Y + 0.5f));
        if (!string.IsNullOrWhiteSpace(factionId)) { var f = EnsureComp<PlanetFactionComponent>(ent); f.FactionId = factionId; }
        return ent;
    }

    private List<string> ResolveFactions(ProceduralBaseGeneratorComponent config, PlanetThreatLevel threat)
    {
        if (config.FactionPool.Count == 0) return new List<string> { "PlanetaryFactionNTExpedition" };
        var pool = config.FactionPool.Distinct().ToList(); _random.Shuffle(pool);
        if (threat == PlanetThreatLevel.Omega10) return new List<string> { pool[0] };
        var count = threat <= PlanetThreatLevel.Peaceful2 ? Math.Min(2, pool.Count) : Math.Min(Math.Max(2, config.MaxFactions), pool.Count);
        return pool.Take(Math.Max(1, count)).ToList();
    }

    private List<Vector2i> BuildOrigins(ProceduralBaseGeneratorComponent config, int factionCount, bool isOmega)
    {
        var origins = new List<Vector2i>();
        if (factionCount <= 0) return origins;
        if (isOmega || factionCount == 1) { origins.Add(new Vector2i(-config.BaseSize.X / 2, -config.BaseSize.Y / 2)); return origins; }
        var spacing = Math.Max(config.MinFactionSpacing, config.BaseSize.X + 80);
        var startX = -((factionCount - 1) * spacing) / 2;
        for (var i = 0; i < factionCount; i++)
            origins.Add(new Vector2i(startX + i * spacing - config.BaseSize.X / 2, (i % 2 == 0 ? -1 : 1) * (spacing / 4) - config.BaseSize.Y / 2));
        return origins;
    }

    private static Vector2i FindGarageCenter(List<GeneratedBuilding> buildings, Box2i baseBounds)
    {
        foreach (var b in buildings) if (b.Type == BuildingType.Garage) return Center(b.OuterBounds);
        return Center(baseBounds);
    }

    private static List<Vector2i> BuildRoadPath(Vector2i garageCenter, Vector2i roadAnchor, PerimeterSide side, Box2i baseBounds)
    {
        var road = new HashSet<Vector2i>();
        var gateInside = side switch
        {
            PerimeterSide.South => new Vector2i(roadAnchor.X, baseBounds.Bottom + 1),
            PerimeterSide.North => new Vector2i(roadAnchor.X, baseBounds.Top - 2),
            PerimeterSide.West => new Vector2i(baseBounds.Left + 1, roadAnchor.Y),
            PerimeterSide.East => new Vector2i(baseBounds.Right - 2, roadAnchor.Y),
            _ => roadAnchor,
        };
        AddManhattanRoad(road, garageCenter, gateInside, 2);
        AddManhattanRoad(road, gateInside, roadAnchor, 2);
        return road.ToList();
    }

    private static void AddManhattanRoad(HashSet<Vector2i> road, Vector2i from, Vector2i to, int width)
    {
        var x = from.X; var y = from.Y;
        while (x != to.X) { AddWidth(road, x, y, width, true); x += x < to.X ? 1 : -1; }
        while (y != to.Y) { AddWidth(road, x, y, width, false); y += y < to.Y ? 1 : -1; }
        AddWidth(road, to.X, to.Y, width, true);
    }

    private static void AddWidth(HashSet<Vector2i> road, int x, int y, int width, bool horizontal)
    {
        for (var i = 0; i < width; i++) road.Add(horizontal ? new Vector2i(x, y + i) : new Vector2i(x + i, y));
    }

    private static Vector2i Center(Box2i box) => new((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);

    public sealed record GeneratedBuilding(Box2i OuterBounds, Vector2i DoorPosition, BuildingType Type, bool IsRuined);

    public static class CompoundLayoutMath
    {
        public static List<GeneratedBuilding> GenerateCompoundLayout(Box2i baseBounds, IRobustRandom random, bool isRuinedCity = false)
        {
            var buildableArea = baseBounds.Enlarged(-4);
            var minLeafSize = isRuinedCity ? 14 : 11;
            var maxLeafSize = isRuinedCity ? 28 : 20;
            var leaves = new List<Box2i>();
            SplitSpaceBsp(buildableArea, minLeafSize, maxLeafSize, random, leaves);
            random.Shuffle(leaves);

            var requiredRoles = new Queue<BuildingType>();
            if (!isRuinedCity)
            {
                requiredRoles.Enqueue(BuildingType.Headquarters);
                requiredRoles.Enqueue(BuildingType.Warehouse);
                requiredRoles.Enqueue(BuildingType.PowerPlant);
                requiredRoles.Enqueue(BuildingType.Barracks);
                requiredRoles.Enqueue(BuildingType.Garage);
                requiredRoles.Enqueue(BuildingType.Medbay);
            }

            var buildings = new List<GeneratedBuilding>();
            var baseCenter = Center(baseBounds);
            foreach (var leaf in leaves)
            {
                var buildingBox = leaf.Enlarged(-2);
                if (buildingBox.Width < 5 || buildingBox.Height < 5) continue;
                var role = isRuinedCity ? BuildingType.RuinedBlock : (requiredRoles.Count > 0 ? requiredRoles.Dequeue() : BuildingType.Barracks);
                var doorPos = CalculateStreetFacingDoor(buildingBox, baseCenter);
                buildings.Add(new GeneratedBuilding(buildingBox, doorPos, role, isRuinedCity));
            }
            return buildings;
        }

        private static void SplitSpaceBsp(Box2i area, int minSize, int maxSize, IRobustRandom random, List<Box2i> resultLeaves)
        {
            if (area.Width <= maxSize && area.Height <= maxSize) { resultLeaves.Add(area); return; }
            bool splitHorizontally = area.Width > area.Height && (float) area.Width / area.Height >= 1.25f ? false :
                                     area.Height > area.Width && (float) area.Height / area.Width >= 1.25f ? true : random.Prob(0.5f);
            var maxDim = splitHorizontally ? area.Height : area.Width;
            if (maxDim < minSize * 2) { resultLeaves.Add(area); return; }
            var splitOffset = random.Next(minSize, maxDim - minSize + 1);
            if (splitHorizontally)
            {
                var splitY = area.Bottom + splitOffset;
                SplitSpaceBsp(new Box2i(area.Left, area.Bottom, area.Right, splitY), minSize, maxSize, random, resultLeaves);
                SplitSpaceBsp(new Box2i(area.Left, splitY, area.Right, area.Top), minSize, maxSize, random, resultLeaves);
            }
            else
            {
                var splitX = area.Left + splitOffset;
                SplitSpaceBsp(new Box2i(area.Left, area.Bottom, splitX, area.Top), minSize, maxSize, random, resultLeaves);
                SplitSpaceBsp(new Box2i(splitX, area.Bottom, area.Right, area.Top), minSize, maxSize, random, resultLeaves);
            }
        }

        private static Vector2i CalculateStreetFacingDoor(Box2i building, Vector2i baseCenter)
        {
            var c = Center(building);
            var dx = baseCenter.X - c.X; var dy = baseCenter.Y - c.Y;
            if (Math.Abs(dx) > Math.Abs(dy))
                return new Vector2i(dx > 0 ? building.Right - 1 : building.Left, (building.Bottom + building.Top) / 2);
            return new Vector2i((building.Left + building.Right) / 2, dy > 0 ? building.Top - 1 : building.Bottom);
        }
    }

    public sealed record CheckpointBlueprint(Box2i InspectionZone, Box2i GuardBoothBounds, List<Vector2i> OuterGate, List<Vector2i> InnerGate, Vector2i RoadAnchorPoint, PerimeterSide Side);

    public static class PerimeterDefenseMath
    {
        public static CheckpointBlueprint GenerateCheckpoint(Box2i baseBounds, Vector2i garageCenter)
        {
            var distNorth = Math.Abs(baseBounds.Top - garageCenter.Y);
            var distSouth = Math.Abs(garageCenter.Y - baseBounds.Bottom);
            var distEast = Math.Abs(baseBounds.Right - garageCenter.X);
            var distWest = Math.Abs(garageCenter.X - baseBounds.Left);
            var minDist = Math.Min(Math.Min(distNorth, distSouth), Math.Min(distEast, distWest));
            var side = minDist == distNorth ? PerimeterSide.North : minDist == distSouth ? PerimeterSide.South : minDist == distEast ? PerimeterSide.East : PerimeterSide.West;

            var outerGate = new List<Vector2i>();
            var innerGate = new List<Vector2i>();
            Box2i inspectionZone; Box2i guardBooth; Vector2i roadAnchor;
            const int halfGate = 2; const int lockLength = 6;
            switch (side)
            {
                case PerimeterSide.South:
                {
                    var cxS = Math.Clamp(garageCenter.X, baseBounds.Left + 8, baseBounds.Right - 8);
                    int yInS = baseBounds.Bottom; int yOutS = baseBounds.Bottom - lockLength;
                    for (var x = cxS - halfGate; x <= cxS + halfGate; x++) { innerGate.Add(new Vector2i(x, yInS)); outerGate.Add(new Vector2i(x, yOutS)); }
                    inspectionZone = new Box2i(cxS - halfGate, yOutS + 1, cxS + halfGate + 1, yInS);
                    guardBooth = new Box2i(cxS + halfGate + 1, yOutS, cxS + halfGate + 5, yInS + 1);
                    roadAnchor = new Vector2i(cxS, yOutS - 2); break;
                }
                case PerimeterSide.North:
                {
                    var cxN = Math.Clamp(garageCenter.X, baseBounds.Left + 8, baseBounds.Right - 8);
                    int yInN = baseBounds.Top - 1; int yOutN = baseBounds.Top - 1 + lockLength;
                    for (var x = cxN - halfGate; x <= cxN + halfGate; x++) { innerGate.Add(new Vector2i(x, yInN)); outerGate.Add(new Vector2i(x, yOutN)); }
                    inspectionZone = new Box2i(cxN - halfGate, yInN + 1, cxN + halfGate + 1, yOutN);
                    guardBooth = new Box2i(cxN + halfGate + 1, yInN, cxN + halfGate + 5, yOutN + 1);
                    roadAnchor = new Vector2i(cxN, yOutN + 2); break;
                }
                case PerimeterSide.West:
                {
                    var cyW = Math.Clamp(garageCenter.Y, baseBounds.Bottom + 8, baseBounds.Top - 8);
                    int xInW = baseBounds.Left; int xOutW = baseBounds.Left - lockLength;
                    for (var y = cyW - halfGate; y <= cyW + halfGate; y++) { innerGate.Add(new Vector2i(xInW, y)); outerGate.Add(new Vector2i(xOutW, y)); }
                    inspectionZone = new Box2i(xOutW + 1, cyW - halfGate, xInW, cyW + halfGate + 1);
                    guardBooth = new Box2i(xOutW, cyW + halfGate + 1, xInW + 1, cyW + halfGate + 5);
                    roadAnchor = new Vector2i(xOutW - 2, cyW); break;
                }
                default:
                {
                    var cyE = Math.Clamp(garageCenter.Y, baseBounds.Bottom + 8, baseBounds.Top - 8);
                    int xInE = baseBounds.Right - 1; int xOutE = baseBounds.Right - 1 + lockLength;
                    for (var y = cyE - halfGate; y <= cyE + halfGate; y++) { innerGate.Add(new Vector2i(xInE, y)); outerGate.Add(new Vector2i(xOutE, y)); }
                    inspectionZone = new Box2i(xInE + 1, cyE - halfGate, xOutE, cyE + halfGate + 1);
                    guardBooth = new Box2i(xInE, cyE + halfGate + 1, xOutE + 1, cyE + halfGate + 5);
                    roadAnchor = new Vector2i(xOutE + 2, cyE); break;
                }
            }
            return new CheckpointBlueprint(inspectionZone, guardBooth, outerGate, innerGate, roadAnchor, side);
        }

        public static List<Vector2i> GenerateMinefield(Box2i baseBounds, int mineBeltDepth, HashSet<Vector2i> safeRoadTiles, IRobustRandom random, float density = 0.06f)
        {
            var mines = new List<Vector2i>();
            var innerExclusion = baseBounds.Enlarged(2);
            var outerMineBounds = innerExclusion.Enlarged(mineBeltDepth);
            for (var x = outerMineBounds.Left; x < outerMineBounds.Right; x++)
            for (var y = outerMineBounds.Bottom; y < outerMineBounds.Top; y++)
            {
                var pos = new Vector2i(x, y);
                if (innerExclusion.Contains(pos) || safeRoadTiles.Contains(pos)) continue;
                if (random.Prob(density)) mines.Add(pos);
            }
            return mines;
        }
    }
}
