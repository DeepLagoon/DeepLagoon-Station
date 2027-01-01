using Robust.Shared.Prototypes;

namespace Content.Server.Nutrition.Components;

/// <summary>
/// Opt in to carrying chemistry differences from the source prototype through a
/// one-to-one item processing step. Both products must opt in and use the food solution.
/// </summary>
[RegisterComponent]
public sealed partial class FoodProcessChemistryComponent : Component
{
    /// <summary>
    /// The ordinary source recipe used by a shared one-to-one processing chain,
    /// if this variant adds chemistry not represented in the normal result.
    /// Without an override the actual entity prototype is the recipe reference.
    /// </summary>
    [DataField] public EntProtoId? ReferencePrototype;
}
