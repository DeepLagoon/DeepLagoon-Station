using System.Numerics;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared.Atmos;
using Robust.Shared.Map.Components;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ThrusterSystem
{
    // Batch construction, door and grid edits. Flying an unchanged ship requires no ray scans.
    private readonly HashSet<EntityUid> _dirtyExhaustGrids = new();

    private void OnAirtightChanged(ref AirtightChanged args)
    {
        if (args.Position.Grid.IsValid())
            _dirtyExhaustGrids.Add(args.Position.Grid);
        if (Transform(args.Entity).GridUid is { } grid)
            _dirtyExhaustGrids.Add(grid);
    }

    private void RefreshExhaustClearance()
    {
        if (_dirtyExhaustGrids.Count == 0)
            return;

        var thrusters = GetEntityQuery<ThrusterComponent>();
        var transforms = GetEntityQuery<TransformComponent>();
        foreach (var grid in _dirtyExhaustGrids)
        {
            if (!TryComp<ShuttleComponent>(grid, out var shuttle))
                continue;

            for (var index = 0; index < shuttle.LinearThrusters.Length; index++)
            {
                var changed = false;
                foreach (var uid in shuttle.LinearThrusters[index])
                {
                    if (!thrusters.TryGetComponent(uid, out var thruster) ||
                        !transforms.TryGetComponent(uid, out var xform))
                        continue;

                    var blocked = IsExhaustBlocked(uid, thruster, xform);
                    if (blocked == thruster.ExhaustBlocked)
                        continue;

                    thruster.ExhaustBlocked = blocked;
                    changed = true;
                }

                if (changed)
                    RefreshLinearThrust(shuttle, index);
            }
        }

        _dirtyExhaustGrids.Clear();
    }

    private bool IsExhaustBlocked(EntityUid uid, ThrusterComponent thruster, TransformComponent xform)
    {
        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return false;

        // The large nozzle is offset from the anchor. Its local X span covers two or three
        // parallel lanes. Local +Y is the exhaust, opposite to the force direction.
        var first = 0;
        var last = 0;
        foreach (var point in thruster.BurnPoly)
        {
            var lane = (int) MathF.Floor(point.X + 0.5f);
            first = Math.Min(first, lane);
            last = Math.Max(last, lane);
        }

        var forward = xform.LocalRotation.Opposite().GetCardinalDir().ToIntVec();
        var right = new Vector2i(forward.Y, -forward.X);
        var axis = forward.X == 0
            ? AtmosDirection.North | AtmosDirection.South
            : AtmosDirection.East | AtmosDirection.West;
        var origin = _transform.GetGridTilePositionOrDefault((uid, xform), grid);
        var maps = _mapSystem;
        var airtight = GetEntityQuery<AirtightComponent>();
        for (var lane = first; lane <= last; lane++)
        {
            // A gap can be followed by another part of this hull. Never query nearby grids.
            for (var pos = origin + right * lane + forward;
                 grid.LocalAABB.Contains((pos + new Vector2(0.5f)) * grid.TileSize);
                 pos += forward)
            {
                if (!maps.TryGetTile(grid, pos, out var tile) || tile.IsEmpty)
                    continue;

                if (!_turf.IsSpace(tile))
                    return true;

                // Lattice and catwalks are open, but an anchored wall or a closed door
                // on the same lattice can still seal the path along the exhaust axis.
                foreach (var ent in maps.GetAnchoredEntities(gridUid, grid, pos))
                {
                    if (airtight.TryGetComponent(ent, out var seal) && seal.AirBlocked &&
                        (seal.AirBlockedDirection & axis) != 0)
                        return true;
                }
            }
        }

        return false;
    }
}
