using Robust.Shared.Maths;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent]
public sealed partial class SquadMoveOrderComponent : Component
{
    [DataField]
    public Vector2i? TargetTile;
}
