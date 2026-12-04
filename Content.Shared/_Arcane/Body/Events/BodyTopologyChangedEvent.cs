namespace Content.Shared.Body.Events;

[ByRefEvent]
public readonly record struct BodyTopologyChangedEvent(EntityUid Part, EntityUid Parent);
