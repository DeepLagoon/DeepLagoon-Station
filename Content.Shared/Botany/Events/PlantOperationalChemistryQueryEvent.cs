using System;
using System.Collections.Generic;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Events;

public readonly record struct PlantChemistryAmount(ProtoId<ReagentPrototype> Id, FixedPoint2 Amount);

/// <summary>Local server-directed read on the owned produce genetics snapshot. A null result
/// leaves ordinary native potency-only chemistry unchanged. Never networks genetic data.</summary>
[ByRefEvent]
public struct PlantOperationalChemistryQueryEvent(EntProtoId prototype, float operationalPotency, int? priorHarvests = null, bool? moderateToxins = null)
{
    public readonly EntProtoId Prototype = prototype;
    public readonly float OperationalPotency = operationalPotency;
    // Only the authoritative harvest batch supplies this context. Never infer
    // a count from a genotype snapshot or the age of the living plant.
    public readonly int? PriorHarvests = priorHarvests;
    // Real new-batch tray context only; no tray read from a snapshot, seed or retry.
    public readonly bool? ModerateToxins = moderateToxins;
    public IReadOnlyList<PlantChemistryAmount>? Amounts;

}
