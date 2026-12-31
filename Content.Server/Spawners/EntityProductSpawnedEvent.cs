namespace Content.Server.Spawners;

/// <summary>
/// Raised locally on the source after an immediate destruction or butchering
/// product has spawned, while the source is still available. Each spawned
/// entity (including a stack with its final count) receives a separate event.
/// </summary>
[ByRefEvent]
public readonly record struct EntityProductSpawnedEvent(EntityUid Product);
