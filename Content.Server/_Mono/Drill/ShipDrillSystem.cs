using System.Numerics;
using Content.Server._Mono.Planets;
using Content.Server.Gatherable;
using Content.Server.Power.EntitySystems;
using Content.Server.Salvage.Expeditions;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Drill;

public partial class ShipDrillSystem : EntitySystem
{

    [Dependency] private EntityLookupSystem _look = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private ITileDefinitionManager _tileDef = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private GatherableSystem _gather = default!;

    private List<Entity<MapGridComponent>> _grids = new();
    private readonly HashSet<EntityUid> _ents = new();
    private readonly HashSet<TileRef> _nonEmptyTiles = new();
    private readonly List<(Vector2i GridIndices, Tile Tile)> _tileChanges = new();

    private const float UpdateCooldown = 0.25f;
    private float _updateTimer;
    private readonly List<EntityUid> _cycleDrills = new();
    private int _nextDrill;

    public override void Update(float frameTime)
    {
        if (_updateTimer >= UpdateCooldown)
        {
            _updateTimer -= UpdateCooldown;
            _cycleDrills.Clear();
            _nextDrill = 0;
            var drills = EntityQueryEnumerator<ShipDrillComponent>();
            while (drills.MoveNext(out var uid, out _))
                _cycleDrills.Add(uid);
        }
        else
        {
            _updateTimer += frameTime;
        }

        // Keep the existing cycle, spreading its drills across the simulation ticks.
        // By the time the next cycle can start, every entry in this one has had its turn.
        var fractionDue = Math.Clamp((_updateTimer + frameTime) / UpdateCooldown, 0f, 1f);
        var due = Math.Min(_cycleDrills.Count, Math.Max(1, (int) MathF.Ceiling(_cycleDrills.Count * fractionDue)));
        while (_nextDrill < due)
        {
            var uid = _cycleDrills[_nextDrill++];
            if (!TryComp<ShipDrillComponent>(uid, out var comp) || TerminatingOrDeleted(uid) ||
                EntityManager.IsQueuedForDeletion(uid) || MetaData(uid).EntityPaused)
                continue;

            var xform = Transform(uid);
            // Block all drilling on expedition and planet maps, including drills aboard visiting ships.
            if (HasComp<SalvageExpeditionComponent>(xform.MapUid) ||
                HasComp<PlanetMapComponent>(xform.MapUid))
                continue;

            if (!this.IsPowered(uid, EntityManager))
                continue;

            var coords = _xform.GetMapCoordinates(uid);
            var angle = _xform.GetWorldRotation(uid);
            var dGrid = xform.GridUid;

            if (!dGrid.HasValue)
                continue;

            var dVec = comp.DrillSize / 2;
            var tVec = new Vector2(0.25f, 0.25f);

            var worldBox = new Box2Rotated(
                new Box2(coords.Offset(-dVec + comp.DrillOffsets).Position, coords.Offset(dVec + comp.DrillOffsets).Position),
                angle,
                coords.Position);

            /// I dont want to do this but RT lookups being so evil is fucking insane.
            /// Apparently tile lookup is bigger than entity lookup for literally 0 reason.
            var tileWorldBox = new Box2Rotated(
                new Box2(coords.Offset(-dVec + tVec + comp.DrillOffsets).Position, coords.Offset(dVec - tVec + comp.DrillOffsets).Position),
                angle,
                coords.Position);

            _grids.Clear();
            _map.FindGridsIntersecting(coords.MapId, worldBox, ref _grids);

            foreach (var grid in _grids)
            {
                if (grid.Owner == dGrid)
                    continue;

                _ents.Clear();
                _nonEmptyTiles.Clear();
                _look.GetEntitiesIntersecting(grid.Owner, worldBox, _ents, LookupFlags.Static);

                foreach (var ent in _ents)
                {
                    comp.DrillType?.Drill(ent, uid, this, EntityManager);
                    var tileRef = _map.GetTileRef(grid.Owner, grid, Transform(ent).Coordinates);
                    _nonEmptyTiles.Add(tileRef);
                }

                if (_turf.IsIndestructibleGround(grid.Owner))
                    continue;

                _tileChanges.Clear();
                foreach (var tileRef in _map.GetTilesIntersecting(grid.Owner, grid, tileWorldBox))
                {
                    if (_nonEmptyTiles.Contains(tileRef) ||
                        comp.TileWhitelist != null && !comp.TileWhitelist.Contains(_tileDef[tileRef.Tile.TypeId].ID))
                        continue;

                    _tileChanges.Add((tileRef.GridIndices, Tile.Empty));
                }

                // A cut spanning several tiles only needs one collision rebuild per affected chunk.
                if (_tileChanges.Count == 1)
                    _map.SetTile(grid, _tileChanges[0].GridIndices, Tile.Empty);
                else if (_tileChanges.Count > 1)
                    _map.SetTiles(grid, _tileChanges);
            }
        }
    }
}

