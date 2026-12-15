using Content.Shared._DeepLagoon.PlanetaryFactions;
using System.Numerics;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Events;

public sealed class PlanetFactionRelationChangedEvent : EntityEventArgs
{
    public EntityUid FactionA { get; }
    public EntityUid FactionB { get; }
    public FactionRelationState OldState { get; }
    public FactionRelationState NewState { get; }
    public float Tension { get; }
    public PlanetFactionRelationChangedEvent(EntityUid a, EntityUid b, FactionRelationState oldState, FactionRelationState newState, float tension)
    { FactionA = a; FactionB = b; OldState = oldState; NewState = newState; Tension = tension; }
}

public sealed class FactionThreatIncidentEvent : EntityEventArgs
{
    public EntityUid Headquarters { get; }
    public ThreatCounterType ThreatType { get; }
    public float Amount { get; }
    public string Description { get; }
    public FactionThreatIncidentEvent(EntityUid headquarters, ThreatCounterType threatType, float amount, string description)
    { Headquarters = headquarters; ThreatType = threatType; Amount = amount; Description = description; }
}

public sealed class HqReinforcementRequestedEvent : EntityEventArgs
{
    public EntityUid Headquarters { get; }
    public EntityUid Threat { get; }
    public string Reason { get; }
    public HqReinforcementRequestedEvent(EntityUid headquarters, EntityUid threat, string reason)
    { Headquarters = headquarters; Threat = threat; Reason = reason; }
}

public sealed class SquadBotReportEvent : EntityEventArgs
{
    public EntityUid Leader { get; }
    public EntityUid Reporter { get; }
    public string ReportType { get; }
    public EntityUid? Target { get; }
    public Vector2? WorldPosition { get; }
    public TimeSpan Timestamp { get; }
    public SquadBotReportEvent(EntityUid leader, EntityUid reporter, string reportType, EntityUid? target, Vector2? worldPosition, TimeSpan timestamp)
    { Leader = leader; Reporter = reporter; ReportType = reportType; Target = target; WorldPosition = worldPosition; Timestamp = timestamp; }
}

public sealed class SquadVolleyOrderEvent : EntityEventArgs
{
    public EntityUid Leader { get; }
    public EntityUid? Target { get; }
    public SquadVolleyOrderEvent(EntityUid leader, EntityUid? target) { Leader = leader; Target = target; }
}
