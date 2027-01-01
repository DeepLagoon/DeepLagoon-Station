using Robust.Shared.Serialization;

namespace Content.Shared.Botany;

[Serializable, NetSerializable]
public enum PlantGene : byte
{
    Endurance, Yield, Lifespan, Maturation, Production, Potency,
    WaterConsumption, NutrientConsumption, LowHeatTolerance, HighHeatTolerance,
    LowPressureTolerance, HighPressureTolerance, WeedTolerance, PestTolerance, ToxinsTolerance, ToxinUptakeDivisor,
}

[Serializable, NetSerializable]
public enum PlantGeneAction : byte { Capture, Apply, Clear }

[Serializable, NetSerializable]
public sealed class PlantGeneMessage(NetEntity target, uint revision, PlantGene gene, PlantGeneAction action, float value = 0)
    : BoundUserInterfaceMessage
{
    public readonly NetEntity Target = target;
    public readonly uint Revision = revision;
    public readonly PlantGene Gene = gene;
    public readonly PlantGeneAction Action = action;
    public readonly float Value = value;
}

[Serializable, NetSerializable]
public readonly record struct AnalyzerGeneSample(PlantGene Gene, float Value, int Count)
{
    public static bool IsOrdinary(PlantGene gene, float value) => float.IsFinite(value) && gene switch
    {
        PlantGene.Endurance => value > 0,
        PlantGene.Lifespan => value >= 0,
        PlantGene.Maturation => value >= 1,
        PlantGene.Production => value >= 3,
        PlantGene.Potency => value is >= 0 and <= 50,
        PlantGene.Yield => value is >= 0 and <= 6 && value == MathF.Truncate(value),
        _ => false,
    };

    public bool CanApply(Dictionary<PlantGene, float> genes) =>
        Count > 0 && IsOrdinary(Gene, Value) && genes.TryGetValue(Gene, out var current) && current != Value;

    public static bool TryCapture(List<AnalyzerGeneSample> bank, PlantGene gene, float value)
    {
        if (!IsOrdinary(gene, value))
            return false;
        var i = bank.FindIndex(s => s.Gene == gene && s.Value == value);
        if (i < 0)
            bank.Add(new(gene, value, 1));
        else if (bank[i].Count < int.MaxValue)
            bank[i] = bank[i] with { Count = bank[i].Count + 1 };
        else
            return false;
        return true;
    }

    public static void SpendOne(List<AnalyzerGeneSample> bank, int i)
    {
        if (bank[i].Count == 1)
            bank.RemoveAt(i);
        else
            bank[i] = bank[i] with { Count = bank[i].Count - 1 };
    }
}
