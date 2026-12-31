using Content.Shared.Chemistry.Reagent;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Events;

/// <summary>Called only by the native random chemical mutation after its weighted reagent and
/// quantity roll select a reagent that already exists in this plant. Cancelling loses this roll.
/// Never raised for chemical additions, deliberate transfer, species changes or crossbreeding.</summary>
[ByRefEvent]
public record struct PlantExistingChemicalMutationAttemptEvent(EntProtoId Prototype,
    ProtoId<ReagentPrototype> Chemical, bool Cancelled = false);
