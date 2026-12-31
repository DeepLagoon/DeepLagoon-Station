using Content.Shared._DeepLagoon.Construction;
using Robust.Shared.Map.Components;

namespace Content.Server._DeepLagoon.Construction;

/// <summary>Validate occupied tiles after startup, including parked grids that skip MapInit.</summary>
public sealed class TabletopConsoleCleanupSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private ConsolePlacementSystem _placement = default!;

    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _pending = new();
    private readonly List<EntityUid> _tabletops = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<ConsolePlacementComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<ConsolePlacementComponent, EntityUnpausedEvent>(OnUnpaused);
    }

    private void OnAnchorChanged(Entity<ConsolePlacementComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (args.Anchored)
            Schedule(args.Transform);
    }

    private void OnUnpaused(Entity<ConsolePlacementComponent> ent, ref EntityUnpausedEvent args)
    {
        // Incremental loading starts components over multiple ticks on a paused staging map.
        if (ent.Comp.Kind == ConsolePlacementKind.Tabletop)
            Schedule(Transform(ent));
    }

    private void Schedule(TransformComponent transform)
    {
        if (transform.Anchored && transform.GridUid is { } grid && TryComp<MapGridComponent>(grid, out var mapGrid))
            _pending.Add((grid, _maps.TileIndicesFor(grid, mapGrid, transform.Coordinates)));
    }

    public override void Update(float frameTime)
    {
        foreach (var (grid, tile) in _pending)
        {
            if (!TryComp<MapGridComponent>(grid, out var mapGrid) || MetaData(grid).EntityPaused)
                continue;

            var floorEquipment = false;
            _tabletops.Clear();
            foreach (var uid in _maps.GetAnchoredEntities(grid, mapGrid, tile))
            {
                // Construction briefly has both the old frame and its replacement on the tile.
                if (!HasComp<ConsolePlacementComponent>(uid) || TerminatingOrDeleted(uid) ||
                    EntityManager.IsQueuedForDeletion(uid))
                    continue;

                switch (_placement.Kind(Prototype(uid)))
                {
                    case ConsolePlacementKind.Tabletop:
                        _tabletops.Add(uid);
                        break;
                    case ConsolePlacementKind.Floor:
                        floorEquipment = true;
                        break;
                }
            }

            // Decide for the whole stack before queuing any deletion. No winner by load order.
            if (_tabletops.Count == 0 || !floorEquipment && _tabletops.Count == 1)
                continue;

            Log.Info($"Removing {_tabletops.Count} conflicting tabletop consoles on grid {grid} at {tile}.");
            foreach (var uid in _tabletops)
                QueueDel(uid);
        }
        _pending.Clear();
    }
}
