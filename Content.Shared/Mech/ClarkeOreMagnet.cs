namespace Content.Shared.Mech;

public static class ClarkeOreMagnet
{
    public const string SlotId = "clarke-ore-bag-slot";
}

/// <summary>Queries the chassis instead of using the bag's handheld magnet toggle while mounted.</summary>
[ByRefEvent]
public record struct ClarkeOreMagnetQueryEvent(EntityUid Bag, float Range = 0f);
