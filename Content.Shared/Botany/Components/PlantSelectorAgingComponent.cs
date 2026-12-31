using Robust.Shared.GameStates;

namespace Content.Shared.Botany.Components;

/// <summary>
/// Transient living-plant clock. Never part of genetics or a botany snapshot.
/// Clients receive only the number of half-ticks deferred, not map ownership or harvest history.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class PlantSelectorAgingComponent : Component
{
    [AutoNetworkedField] public int DeferredHalfTicks;

    // Server runtime identity and, for an exceptionally retained plant, round-start history.
    public string? RoundSeed;
    public string? SpeciesId;
    public int HarvestFloor;
}
