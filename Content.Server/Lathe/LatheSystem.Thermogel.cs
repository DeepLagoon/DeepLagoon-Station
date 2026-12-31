using Content.Server.Construction;
using Content.Server.Lathe.Components;
using Content.Shared.FixedPoint;

namespace Content.Server.Lathe;

public sealed partial class LatheSystem
{
    private const string ThermogelReagent = "DLBotanicalThermogel";
    private static readonly FixedPoint2 ThermogelCost = FixedPoint2.FromCents(20);
    private const float ThermogelFullReduction = 0.6f;

    /// <summary>
    /// Called only when an operating heat-producing lathe deposits heat in a real
    /// gas mixture, after the existing high-temperature safety check. Consume
    /// only actual thermogel in the ordinary lubricant reservoir. Low volume
    /// scales the benefit; no free effect from contaminants or negative heat.
    /// </summary>
    internal float ReduceHeatWithThermogel(Entity<LatheHeatProducingComponent> lathe)
    {
        var energy = lathe.Comp.EnergyPerSecond;
        if (energy <= 0 ||
            !_solution.TryGetSolution(lathe.Owner, "lube", out var entity, out var lube) ||
            lube.GetTotalPrototypeQuantity(ThermogelReagent) <= FixedPoint2.Zero)
            return energy;

        var removed = lube.RemoveReagent(ThermogelReagent, ThermogelCost, ignoreReagentData: true);
        if (removed <= FixedPoint2.Zero)
            return energy;

        // Removing an inert reagent cannot create new reaction ingredients.
        _solution.UpdateChemicals(entity.Value, needsReactionsProcessing: false);
        return energy * (1f - ThermogelFullReduction * (removed / ThermogelCost).Float());
    }

    private void AppendThermogelUpgradeInfo(Entity<LatheHeatProducingComponent> lathe, UpgradeExamineEvent args)
    {
        if (lathe.Comp.EnergyPerSecond <= 0 ||
            !_solution.TryGetSolution(lathe.Owner, "lube", out _, out _))
            return;

        args.AddMarkupLine(Loc.GetString("dl-lathe-thermogel-status"));
    }
}
