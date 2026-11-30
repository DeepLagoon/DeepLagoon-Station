using Robust.Shared.Map;

namespace Content.Server.NPC.Pathfinding;

/// <summary>
/// Connects two disparate locations.
/// </summary>
public struct PathPortal
{
    public readonly int Handle;

    public readonly EntityUid GridA;
    public readonly EntityUid GridB;

    public readonly EntityCoordinates CoordinatesA;
    public readonly EntityCoordinates CoordinatesB;

    public PathPortal(
        int handle,
        EntityUid gridA,
        EntityUid gridB,
        EntityCoordinates coordsA,
        EntityCoordinates coordsB)
    {
        Handle = handle;

        GridA = gridA;
        GridB = gridB;

        CoordinatesA = coordsA;
        CoordinatesB = coordsB;
    }

    public override int GetHashCode()
    {
        return Handle;
    }
}
