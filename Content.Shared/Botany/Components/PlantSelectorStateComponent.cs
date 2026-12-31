namespace Content.Shared.Botany.Components;

/// <summary>
/// Server-owned selector progress on a living plant or its owned genetic snapshot.
/// Does not contain ordinary genes or derived bonuses and is not a plant trait.
/// </summary>
[RegisterComponent]
public sealed partial class PlantSelectorStateComponent : Component
{
    // Node IDs are meaningful only within this species' map for this round.
    [DataField] public string RoundSeed = string.Empty;
    [DataField] public string SpeciesId = string.Empty;
    [DataField] public HashSet<string> OwnedNodes = new(StringComparer.Ordinal) { "root" };
    // Phase27 compatibility mirror; not an independent mode. Canonical field below wins.
    [DataField] public bool? HarvestSingleOverride;
    [DataField] public HarvestType? HarvestModeOverride;
}
