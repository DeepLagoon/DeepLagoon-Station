using System.Collections.Generic;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Events;

/// <summary>Read-only analysis of a current genotype. Unlike the fruit production query, live
/// context is looked up only on an actual living holder; snapshots never invent harvest history.</summary>
[ByRefEvent]
public struct PlantAnalyzerChemistryForecastEvent(EntProtoId prototype, float operationalPotency)
{
    public readonly EntProtoId Prototype = prototype;
    public readonly float OperationalPotency = operationalPotency;
    public IReadOnlyList<PlantChemistryAmount>? Amounts;
}
