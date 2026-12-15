namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent]
public sealed partial class FactionBaseZoneComponent : Component
{
    [DataField] public float Radius = 80f;
    [DataField] public int Tier = 1;
}
