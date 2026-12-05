using System.Linq;
using System.Numerics;
using Content.Shared._DeepLagoon.Mining;
using Content.Shared._Mono.NoDeconstruct;
using Content.Shared.Construction.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._DeepLagoon.Mining;

/// <summary>Identifies the permanent equipment of the public drill site.</summary>
[RegisterComponent]
public sealed partial class DrillSiteEquipmentProtectionComponent : Component
{
    [DataField] public bool? OriginalCanSplit;
    public readonly Dictionary<Vector2i, Tile> Floors = new();
}

[RegisterComponent]
public sealed partial class FixedDrillComponent : Component
{
    [DataField] public EntityUid HomeGrid;
    [DataField] public Vector2i Position;
    [DataField] public string Floor = "Plating";
    [DataField] public byte Variant;
    [DataField] public Angle Rotation;
}

/// <summary>Locks drill-site machines without preventing damage or normal operation.</summary>
public sealed class DrillSiteEquipmentSystem : EntitySystem
{
    private readonly HashSet<EntityUid> _pending = new();
    private bool _restoringFloor;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<LaserDrillComponent, ComponentStartup>((uid, _, _) => _pending.Add(uid));
        SubscribeLocalEvent<LaserDrillComponent, MapInitEvent>((uid, _, _) => Protect(uid));
        SubscribeLocalEvent<LaserDrillComponent, MoveEvent>(OnMoved);
        SubscribeLocalEvent<LaserDrillComponent, UnanchorAttemptEvent>(OnUnanchor);
        SubscribeLocalEvent<FixedDrillComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<FixedDrillComponent, ComponentShutdown>(OnRemoved);
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged, before: new[] { typeof(SharedTransformSystem), typeof(Content.Server.Tiles.RequiresTileSystem) });
    }

    private void OnMoved(Entity<LaserDrillComponent> ent, ref MoveEvent args) => _pending.Add(ent);
    private void OnAnchorChanged(EntityUid uid, FixedDrillComponent component, ref AnchorStateChangedEvent args) => _pending.Add(uid);

    private bool IsDrillSite(EntityUid drill) => HasComp<DrillSiteEquipmentProtectionComponent>(Transform(drill).GridUid);

    private void OnUnanchor(EntityUid uid, LaserDrillComponent comp, UnanchorAttemptEvent args)
    {
        if (HasComp<FixedDrillComponent>(uid) || IsDrillSite(uid)) args.Cancel();
    }

    public override void Update(float frameTime)
    {
        var pending = _pending.ToArray();
        _pending.Clear();
        foreach (var uid in pending)
        {
            if (TerminatingOrDeleted(uid)) continue;
            Protect(uid);
        }
    }

    private void Protect(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid)) return;
        var xform = Transform(uid);
        if (!TryComp<FixedDrillComponent>(uid, out var fixedDrill))
        {
            if (xform.GridUid is not { } home || !HasComp<DrillSiteEquipmentProtectionComponent>(home)) return;
            var grid = Comp<MapGridComponent>(home);
            var position = _maps.CoordinatesToTile(home, grid, xform.Coordinates);
            var tile = _maps.GetTileRef(home, grid, position).Tile;
            fixedDrill = AddComp<FixedDrillComponent>(uid);
            fixedDrill.HomeGrid = home;
            fixedDrill.Position = position;
            fixedDrill.Floor = tile.IsEmpty ? "Plating" : _tiles[tile.TypeId].ID;
            fixedDrill.Variant = tile.Variant;
            fixedDrill.Rotation = xform.LocalRotation;
        }
        if (TerminatingOrDeleted(fixedDrill.HomeGrid) ||
            !TryComp<DrillSiteEquipmentProtectionComponent>(fixedDrill.HomeGrid, out var site) ||
            !TryComp<MapGridComponent>(fixedDrill.HomeGrid, out var homeGrid)) return;
        EnsureComp<NoDeconstructComponent>(uid);
        site.OriginalCanSplit ??= homeGrid.CanSplit;
        homeGrid.CanSplit = false;
        var floor = new Tile(_tiles[fixedDrill.Floor].TileId, 0, fixedDrill.Variant);
        site.Floors[fixedDrill.Position] = floor;
        var protectedFloor = EnsureComp<FixedDrillFloorComponent>(fixedDrill.HomeGrid);
        if (protectedFloor.Tiles.Add(fixedDrill.Position)) Dirty(fixedDrill.HomeGrid, protectedFloor);
        if (_maps.GetTileRef(fixedDrill.HomeGrid, homeGrid, fixedDrill.Position).Tile != floor)
            _maps.SetTile(fixedDrill.HomeGrid, homeGrid, fixedDrill.Position, floor);
        if (xform.GridUid != fixedDrill.HomeGrid || !xform.Anchored)
        {
            _transform.SetCoordinates(uid, new EntityCoordinates(fixedDrill.HomeGrid, (Vector2)fixedDrill.Position + new Vector2(.5f)));
            _transform.SetLocalRotation(uid, fixedDrill.Rotation);
            _transform.AnchorEntity(uid);
        }
    }

    private void OnTileChanged(ref TileChangedEvent args)
    {
        if (_restoringFloor || !TryComp<DrillSiteEquipmentProtectionComponent>(args.Entity, out var site)) return;
        _restoringFloor = true;
        try
        {
            for (var i = 0; i < args.Changes.Length; i++)
            {
                var change = args.Changes[i];
                if (!site.Floors.TryGetValue(change.GridIndices, out var floor) || change.NewTile == floor) continue;
                _maps.SetTile(args.Entity, change.GridIndices, floor);
                // Later listeners must see the actual retained floor, so they do not detach or delete the drill.
                args.Changes[i] = change with { NewTile = floor };
            }
        }
        finally { _restoringFloor = false; }
    }

    private void OnRemoved(EntityUid uid, FixedDrillComponent component, ComponentShutdown args)
    {
        if (TerminatingOrDeleted(component.HomeGrid) ||
            !TryComp<DrillSiteEquipmentProtectionComponent>(component.HomeGrid, out var site)) return;
        var query = AllEntityQuery<FixedDrillComponent>();
        while (query.MoveNext(out var other, out var fixedDrill))
            if (other != uid && !TerminatingOrDeleted(other) && fixedDrill.HomeGrid == component.HomeGrid && fixedDrill.Position == component.Position)
                return;
        site.Floors.Remove(component.Position);
        if (TryComp<FixedDrillFloorComponent>(component.HomeGrid, out var floors) && floors.Tiles.Remove(component.Position))
            Dirty(component.HomeGrid, floors);
        if (site.Floors.Count == 0 && site.OriginalCanSplit is { } original && TryComp<MapGridComponent>(component.HomeGrid, out var grid))
        {
            grid.CanSplit = original;
            site.OriginalCanSplit = null;
        }
    }
}
