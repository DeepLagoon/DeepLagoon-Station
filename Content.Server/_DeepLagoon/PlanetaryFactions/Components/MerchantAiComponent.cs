namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent]
public sealed partial class MerchantAiComponent : Component
{
    [DataField] public EntityUid? EconomyOwner;
    [DataField] public bool CanSellToPlayers = true;
    [DataField] public bool CanBuyFromPlayers = true;
}
