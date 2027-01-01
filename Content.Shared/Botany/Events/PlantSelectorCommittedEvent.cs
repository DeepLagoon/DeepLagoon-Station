using Robust.Shared.GameObjects;
namespace Content.Shared.Botany.Events;

/// <summary>Local post-commit scan refresh. Never raised during payment reservation/rollback.</summary>
[ByRefEvent]
public readonly record struct PlantSelectorCommittedEvent(EntityUid Actor, EntityUid Target);
