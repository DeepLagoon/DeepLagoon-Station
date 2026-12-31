using System.Linq;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.FixedPoint;
using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared.Botany;

/// <summary>
/// Identifies the user interface opened by a plant analyzer.
/// </summary>
[Serializable, NetSerializable]
public enum PlantAnalyzerUiKey : byte
{
    Key,
}

/// <summary>
/// Identifies the user interface opened by a plant tray.
/// </summary>
[Serializable, NetSerializable]
public enum PlantTrayUiKey : byte
{
    Key,
}

/// <summary>
/// State sent to the plant analyzer user interface.
/// </summary>
[Serializable, NetSerializable]
public sealed class BotanyAnalyzerState : BoundUserInterfaceState
{
    public NetEntity Target;
    public uint GeneRevision;
    public Dictionary<PlantGene, float> Genes = [];
    public AnalyzerGeneSample[] Bank = [];
    public PlantGene[] ExtractedGenes = [];
    // False for a current reading, including live read-only scans from an inactive hand.
    public bool IsStale;
    public bool CanEdit;
    public bool CanOpenSelector;
    public bool IsSeed;

    public BotanyAnalyzerState ReadOnlyCopy(uint revision)
    {
        var copy = (BotanyAnalyzerState) MemberwiseClone();
        copy.GeneRevision = revision;
        copy.IsStale = true;
        copy.CanEdit = false;
        copy.CanOpenSelector = false;
        return copy;
    }
    public string? Name;
    public AnalyzerTraits? Traits;
    public AnalyzerTraits? Baseline;
    public HarvestType? Harvest;
    public AnalyzerGrowth? Growth;
    public AnalyzerConditions Conditions;
    public Dictionary<Gas, float> Consumed = [];
    public Dictionary<Gas, float> Exuded = [];
    public Dictionary<string, FixedPoint2> Chemicals = [];
    public bool IsProduce;
    public bool HasComposition;
    public List<string> Candidates = [];
    public List<AnalyzerExperimentReading> Experiments = [];
    public List<string> Mutations = [];
    public List<AnalyzerWarning> Warnings = [];
    public List<AnalyzerMutationLevel> MutationLevels = [];

    public bool Matches(BotanyAnalyzerState other)
    {
        return GeneRevision == other.GeneRevision && IsStale == other.IsStale && CanEdit == other.CanEdit && CanOpenSelector == other.CanOpenSelector && IsSeed == other.IsSeed && Bank.SequenceEqual(other.Bank) && ExtractedGenes.SequenceEqual(other.ExtractedGenes) && Genes.SequenceEqual(other.Genes) &&
               Target == other.Target && Name == other.Name && Traits == other.Traits &&
               Baseline == other.Baseline && Harvest == other.Harvest && Growth == other.Growth &&
               Conditions == other.Conditions && IsProduce == other.IsProduce && HasComposition == other.HasComposition &&
               Consumed.SequenceEqual(other.Consumed) && Exuded.SequenceEqual(other.Exuded) &&
               Chemicals.SequenceEqual(other.Chemicals) && Candidates.SequenceEqual(other.Candidates) &&
               Mutations.SequenceEqual(other.Mutations) && Warnings.SequenceEqual(other.Warnings) &&
               MutationLevels.SequenceEqual(other.MutationLevels) && Experiments.SequenceEqual(other.Experiments);
    }
}

[Serializable, NetSerializable]
public readonly record struct AnalyzerTraits(float Endurance, int Yield, float Lifespan, float Maturation,
    float Production, float Potency);

[Serializable, NetSerializable]
public readonly record struct AnalyzerGrowth(float Health, int Age, int Stage, int Stages, int HarvestAge,
    bool Ready, bool Dead, float MaxLevel, float Modifier, float MaxModifier);

[Serializable, NetSerializable]
public readonly record struct AnalyzerMutationLevel(string Table, float Level);

/// <summary>Observations include stored experiment progress, not estimated chance.
/// Numeric readings are display samples; the server's actual condition still controls mutation.</summary>
[Serializable, NetSerializable]
public readonly record struct AnalyzerExperimentReading(
    string Target, PlantExperimentKind Kind, int ElapsedSeconds, int DurationSeconds,
    int CompletedCount, int RequiredCount, float Current, float Threshold,
    float SecondaryCurrent, float SecondaryThreshold, bool ConditionMet,
    bool RecoveryArmed, bool Queued, string? PollenName = null)
{
    public string Localize()
    {
        var title = Loc.GetString("botany-analyzer-experiment-title", ("target", Loc.GetString(Target)));
        string F(float value) => value.ToString("0.#");
        string Percent(float value) => F(value * 100);
        var time = Loc.GetString("botany-analyzer-experiment-time", ("done", ElapsedSeconds), ("total", DurationSeconds));
        var count = Loc.GetString("botany-analyzer-experiment-count", ("done", CompletedCount), ("total", RequiredCount));
        var status = Loc.GetString(Queued ? "botany-analyzer-experiment-queued" : ConditionMet
            ? "botany-analyzer-experiment-condition-ok" : "botany-analyzer-experiment-condition-not-met");
        var detail = Kind switch
        {
            PlantExperimentKind.Blood => Loc.GetString("botany-analyzer-experiment-blood",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("count", count), ("status", status)),
            PlantExperimentKind.Toxin => Loc.GetString("botany-analyzer-experiment-toxin",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("status", status)),
            PlantExperimentKind.Hyperzine => Loc.GetString("botany-analyzer-experiment-hyperzine",
                ("pressure", F(Current)), ("pressureLimit", F(Threshold)), ("gas", Percent(SecondaryCurrent)),
                ("gasLimit", Percent(SecondaryThreshold)), ("time", time), ("count", count), ("status", status)),
            PlantExperimentKind.Pests => Loc.GetString("botany-analyzer-experiment-pests",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("count", count), ("status", status)),
            PlantExperimentKind.Cold => Loc.GetString("botany-analyzer-experiment-cold",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("status", status)),
            PlantExperimentKind.Vacuum => Loc.GetString("botany-analyzer-experiment-vacuum",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("status", status)),
            PlantExperimentKind.Fire => Loc.GetString("botany-analyzer-experiment-fire", ("time", time), ("status", status)),
            PlantExperimentKind.Nothing => Loc.GetString("botany-analyzer-experiment-nothing", ("count", count)),
            PlantExperimentKind.Recovery => Loc.GetString(RecoveryArmed ? "botany-analyzer-experiment-recovery-heal" :
                "botany-analyzer-experiment-recovery-wound", ("reading", Percent(Current)),
                ("low", Percent(Threshold)), ("high", Percent(SecondaryThreshold)), ("count", count)),
            PlantExperimentKind.Cross when PollenName != null => Loc.GetString("botany-analyzer-experiment-cross",
                ("donor", Loc.GetString(PollenName))),
            _ => status,
        };
        return title + ": " + detail;
    }
}


[Serializable, NetSerializable]
public readonly record struct AnalyzerViolation(float Reading, float Limit);

[Serializable, NetSerializable]
public readonly record struct AnalyzerWarning(string Key, string? HealthState = null, float? WeedLimit = null,
    AnalyzerViolation? Violation = null)
{
    public string Localize()
    {
        var culture = IoCManager.Resolve<ILocalizationManager>().DefaultCulture;
        if (Violation is { } sample)
        {
            var reading = sample.Reading.ToString("0.##", culture);
            var limit = sample.Limit.ToString("0.##", culture);
            // Preserve real differences and tiny nonzero readings, rather than
            // reporting a rounded zero which looks like a true vacuum.
            if (reading == limit || sample.Reading != 0f && reading == "0" ||
                sample.Limit != 0f && limit == "0")
            {
                reading = sample.Reading.ToString("R", culture);
                limit = sample.Limit.ToString("R", culture);
            }

            var below = sample.Reading < sample.Limit;
            var direction = !below ? "high" :
                Key == "plant-component-improper-pressure-warning" && sample.Reading == 0f ? "vacuum" : "low";
            return Loc.GetString($"{Key}-cycle", ("reading", reading),
                ("sign", below ? "<" : ">"), ("limit", limit), ("direction", direction));
        }

        return (HealthState, WeedLimit) switch
        {
            ({ } health, _) => Loc.GetString(Key, ("healthState", Loc.GetString(health))),
            (_, { } limit) => Loc.GetString(Key, ("limit", limit.ToString("0.##", culture))),
            _ => Loc.GetString(Key),
        };
    }
}

[Serializable, NetSerializable]
public readonly record struct AnalyzerConditions(float? MinHeat, float? MaxHeat, float? MinPressure,
    float? MaxPressure, float? Toxins, float? Water, float? Nutrients);

/// <summary>
/// Completes the delayed scan performed by a plant analyzer.
/// </summary>
[Serializable, NetSerializable]
public sealed partial class PlantAnalyzerDoAfterEvent : SimpleDoAfterEvent;
