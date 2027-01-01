using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Events;

/// <summary>Server-only directed query on a produce's existing owned genetics snapshot.
/// Initial count is the actual seed extractor roll rounded exactly as native. Does not mutate genes.</summary>
[ByRefEvent]
public record struct PlantSeedExtractionQueryEvent(EntProtoId Prototype, int NativeCount,
    int Count, bool PreventExtraction = false);
