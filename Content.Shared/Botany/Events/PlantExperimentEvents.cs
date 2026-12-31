namespace Content.Shared.Botany.Events;

/// <summary>A whole unit actually processed by the tray's normal metabolism.</summary>
[ByRefEvent]
public readonly record struct PlantReagentMetabolizedEvent(string Reagent, float NutritionBefore, float NutritionAfter);

/// <summary>Server experiment may replace the native pest penalty for a scheduled cycle.</summary>
[ByRefEvent]
public record struct PlantPestExperimentDamageEvent(EntityUid Tray, bool ScheduledCycle, bool Override = false, float Damage = 0);

/// <summary>Read-only projection of actual plant experiments into an open analyzer.
/// Querying a specimen must never start a timer or advance a mutation.</summary>
[ByRefEvent]
public readonly record struct PlantExperimentReadingsQueryEvent(List<AnalyzerExperimentReading> Readings);
