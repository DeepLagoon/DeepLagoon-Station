using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Mining;

/// <summary>Cells occupied by permanent equipment at the public drill site.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class FixedDrillFloorComponent : Component
{
    [DataField, AutoNetworkedField]
    public HashSet<Vector2i> Tiles = new();
}
