using Robust.Shared.GameObjects;

namespace Content.Shared.Botany.Events;

/// <summary>Actual native chronological age change, not a scheduled timer or RNG attempt.</summary>
[ByRefEvent]
public readonly record struct PlantAgeAdjustedEvent(int PreviousAge, int CurrentAge);

/// <summary>Server-authoritative, biological wear age for old-age damage only.</summary>
[ByRefEvent]
public record struct PlantWearAgeQueryEvent(int ChronologicalAge, double WearAge);
