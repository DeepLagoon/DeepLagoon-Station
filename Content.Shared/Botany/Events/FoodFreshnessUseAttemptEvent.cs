using Robust.Shared.GameObjects;

namespace Content.Shared.Botany.Events;

/// <summary>Server-authoritative freshness check on the actual item immediately before
/// consumption. The check never consumes or queues deletion of the item.</summary>
[ByRefEvent]
public record struct FoodFreshnessUseAttemptEvent(bool Cancelled=false);
