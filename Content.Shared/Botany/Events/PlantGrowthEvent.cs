using Content.Shared.Botany.Components;
using Content.Shared.Examine;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Events;

/// <summary>
/// Event of plant growing ticking.
/// </summary>
[ByRefEvent]
public readonly record struct PlantGrowEvent(EntityUid Tray, PlantOperationalStats? Operational = null,
    bool ScheduledCycle = false);

/// <summary>Server observation of readiness at entry to native harvest growth, before self-harvest or readiness update.</summary>
[ByRefEvent]
public readonly record struct PlantHarvestBeforeGrowthEvent(bool ScheduledCycle);

/// <summary>Native transition of an unready crop to ready-to-harvest. Not a full ripe cycle.</summary>
[ByRefEvent]
public readonly record struct PlantHarvestReadiedEvent;

/// <summary>
/// Event raised when a harvest is attempted. Cancel to prevent the harvest.
/// </summary>
[ByRefEvent]
public record struct PlantHarvestAttemptEvent(EntityUid User, EntityUid Target, EntityUid? Used = null, bool Cancelled = false);

/// <summary>
/// Event raised after a plant has been harvested.
/// </summary>
[ByRefEvent]
public readonly record struct PlantHarvestedEvent(EntityUid User, EntityUid Target);

/// <summary>Server decides how much of this crop fits. A partial batch does not finish a cycle.</summary>
[ByRefEvent]
public record struct PlantHarvestBatchEvent(EntityUid User, int Amount, HarvestType Repeat)
{
    public int Issued;
    public int Remaining;
}

[ByRefEvent]
public readonly record struct ProduceGrownEvent(EntityUid? SourceRegion = null);

[ByRefEvent]
public readonly record struct PlantDiedEvent;

[ByRefEvent]
public readonly record struct ExamineHarvestEvent(ExaminedEvent Examine);

/// <summary>
/// Raised after processing a plant's random mutations.
/// </summary>
[ByRefEvent]
public readonly record struct PlantMutationsChangedEvent(EntityUid Plant);

/// <summary>
/// Raised when a plant entity is replaced by a new species entity.
/// </summary>
[ByRefEvent]
public readonly record struct PlantSpeciesChangedEvent(EntityUid OldPlant, EntityUid NewPlant, EntProtoId NewPrototype,
    bool PreservePendingHarvest = true);
