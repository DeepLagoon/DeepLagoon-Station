using Content.Shared.Item;
using Content.Shared.Storage;

namespace Content.Server._WF.SafetyDepositBox;

/// <summary>Only present in the saved root entity, never on a withdrawn item.</summary>
[RegisterComponent]
public sealed partial class SafetyDepositLocationComponent : Component
{
    [DataField(required: true)] public ItemStorageLocation Location;
}

public sealed partial class SafetyDepositBoxSystem
{
    private readonly record struct Placement(ItemStorageLocation Location, ulong Cells);

    private bool TryPlaceItems(Guid boxId, Entity<StorageComponent> box, List<RestoredItem> items)
    {
        var layout = new ItemStorageLocation[items.Count];
        if (TerminatingOrDeleted(box.Owner) || !TryFindLayout(box.Comp.Grid, items, layout))
        {
            Log.Warning($"Cannot fit {items.Count} items in safety deposit box {boxId}");
            return false;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            // Keep each row as a distinct entity, including identical partial stacks.
            if (!_storage.InsertAt((box.Owner, box.Comp), (item.Entity, null), layout[i], out _,
                    playSound: false, stackAutomatically: false) ||
                !box.Comp.Container.Contains(item.Entity))
            {
                Log.Warning($"Cannot restore item {item.RowId} to safety deposit box {boxId} at {layout[i]}");
                return false;
            }
        }

        return true;
    }

    private bool TryFindLayout(IReadOnlyList<Box2i> grid, List<RestoredItem> items, ItemStorageLocation[] layout)
    {
        // The small, medium and large boxes have 4, 8 and 12 cells respectively.
        // Map actual cells rather than assuming a solid rectangle or a zero origin.
        var cells = new Dictionary<Vector2i, ulong>();
        foreach (var rect in grid)
        {
            for (var y = rect.Bottom; y <= rect.Top; y++)
            for (var x = rect.Left; x <= rect.Right; x++)
            {
                if (cells.Count == 64)
                    return false;
                cells.TryAdd((x, y), 1UL << cells.Count);
            }
        }

        if (items.Count > cells.Count)
            return false;

        // First try the exact saved position and direction, even for symmetric items.
        // Only enumerate alternatives when an old or no-longer-valid layout needs them.
        var alternatives = new List<Placement>?[items.Count];
        var failed = new HashSet<(int Index, ulong Occupied)>();
        return Search(0, 0);

        bool Search(int index, ulong occupied)
        {
            if (index == items.Count)
                return true;
            if (failed.Contains((index, occupied)))
                return false;

            var item = items[index];
            if (!TryComp<ItemComponent>(item.Entity, out var component))
                return false;

            if (item.Location is { } saved &&
                saved.Direction is Direction.South or Direction.East or Direction.North or Direction.West &&
                cells.ContainsKey(saved.Position))
            {
                var mask = CellMask(_items.GetAdjustedItemShape((item.Entity, component), saved), Vector2i.Zero);
                if (mask != 0 && (occupied & mask) == 0 && Search(index + 1, occupied | mask))
                {
                    layout[index] = saved;
                    return true;
                }
            }

            foreach (var option in alternatives[index] ??= GetPlacements((item.Entity, component)))
            {
                if ((occupied & option.Cells) != 0 || !Search(index + 1, occupied | option.Cells))
                    continue;

                layout[index] = option.Location;
                return true;
            }

            failed.Add((index, occupied));
            return false;
        }

        List<Placement> GetPlacements(Entity<ItemComponent?> item)
        {
            var options = new List<Placement>();
            var seen = new HashSet<ulong>();
            ReadOnlySpan<Direction> directions = [Direction.South, Direction.East, Direction.North, Direction.West];
            foreach (var direction in directions)
            {
                // Match ItemStorageLocation.Rotation exactly, including -90 degrees for West.
                var angle = direction.ToAngle();
                var shape = _items.GetAdjustedItemShape(item, angle, Vector2i.Zero);
                foreach (var position in cells.Keys)
                {
                    var mask = CellMask(shape, position);
                    if (mask != 0 && seen.Add(mask))
                        options.Add(new Placement(new ItemStorageLocation(angle, position), mask));
                }
            }
            return options;
        }

        ulong CellMask(IReadOnlyList<Box2i> shape, Vector2i offset)
        {
            ulong mask = 0;
            foreach (var rect in shape)
            {
                for (var y = rect.Bottom; y <= rect.Top; y++)
                for (var x = rect.Left; x <= rect.Right; x++)
                {
                    if (!cells.TryGetValue((x + offset.X, y + offset.Y), out var bit))
                        return 0;
                    mask |= bit;
                }
            }
            return mask;
        }
    }
}
