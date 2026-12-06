namespace Content.Server._DeepLagoon.Apartments;

/// <summary>Temporary equipment with a stable home, independent of the loaded apartment grid.</summary>
[RegisterComponent]
public sealed partial class ApartmentChameleonGearComponent : Component
{
    public EntityUid Grid;
    public bool Residential;
    public bool Stowed;
    public ApartmentGearHome? Home;
    public Robust.Shared.Map.EntityCoordinates ReturnCoordinates;
}

public readonly record struct ApartmentGearHome(Robust.Shared.Network.NetUserId Owner, string Template);

/// <summary>A saved return buffer spills only after the entire apartment has loaded.</summary>
[RegisterComponent]
public sealed partial class ApartmentReturnBufferComponent : Component;
