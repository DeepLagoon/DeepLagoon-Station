using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantAtmosphericSystem : SharedPlantAtmosphericSystem
{
    public override void Initialize()
    {
        base.Initialize();
        _holderQuery = GetEntityQuery<PlantHolderComponent>();
        SubscribeLocalEvent<PlantAtmosphericComponent, PlantGrowEvent>(OnPlantGrow, before: [typeof(PlantGrowthSystem)]);
    }

    [Dependency] private AtmosphereSystem _atmosphere = default!;
    [Dependency] private PlantHolderSystem _plantHolder = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private PlantExperimentSystem _experiment = default!;

    // Ordinary atmospheric damage per scheduled 15-second growth cycle. Other
    // hazards (actual fire, toxins, pests, missing gas) keep their own damage.
    internal const float OrdinaryAtmosphereDamageCap = 7f;

    internal enum StressAxis { Temperature, Pressure }

    private EntityQuery<PlantHolderComponent> _holderQuery;

    private void OnPlantGrow(Entity<PlantAtmosphericComponent> ent, ref PlantGrowEvent args)
    {
        if (!_holderQuery.TryComp(ent.Owner, out var holder))
            return;

        var environment = _atmosphere.GetContainingMixture(ent.Owner, true, true) ?? GasMixture.SpaceGas;
        // Tolerances may mutate after this check, before the next scan.
        var effective = args.Operational ?? _plant.GetOperationalStats(ent.Owner);
        var range = effective.TemperatureRange(ent.Comp.LowHeatTolerance, ent.Comp.HighHeatTolerance);
        var heat = EvaluateViolation(environment.Temperature, range.Min, range.Max,
            ent.Comp.HeatToleranceDamage, effective, StressAxis.Temperature, args.ScheduledCycle);
        // Do not suppress a future prototype's explicitly higher base damage.
        var cap = MathF.Max(OrdinaryAtmosphereDamageCap, ent.Comp.HeatToleranceDamage + ent.Comp.PressureToleranceDamage);
        var heatDamage = args.ScheduledCycle ? MathF.Min(heat.Damage, cap) : heat.Damage;
        holder.LastHeatViolation = heat.Violation;
        if (holder.LastHeatViolation.HasValue)
        {
            if (heatDamage != 0f)
                _plantHolder.AdjustsHealth((ent.Owner, holder), -heatDamage);
            holder.ImproperHeat = true;
        }
        else
            holder.ImproperHeat = false;

        var pressure = EvaluateViolation(environment.Pressure, ent.Comp.LowPressureTolerance, ent.Comp.HighPressureTolerance,
            ent.Comp.PressureToleranceDamage, effective, StressAxis.Pressure, args.ScheduledCycle);
        var pressureDamage = args.ScheduledCycle
            ? MathF.Min(pressure.Damage, MathF.Max(0f, cap - heatDamage))
            : pressure.Damage;
        holder.LastPressureViolation = pressure.Violation;
        if (holder.LastPressureViolation.HasValue)
        {
            if (!_experiment.TryHyperzineStress(ent.Owner, args, effective, environment) &&
                pressureDamage != 0f)
                _plantHolder.AdjustsHealth((ent.Owner, holder), -pressureDamage);
            holder.ImproperPressure = true;
        }
        else
        {
            holder.ImproperPressure = false;
            _experiment.TryHyperzineStress(ent.Owner, args, effective, environment);
        }

        Dirty(ent);
    }

    internal static (AnalyzerViolation? Violation, float Damage) EvaluateViolation(
        float reading, float min, float max, float damage, PlantOperationalStats effective,
        StressAxis axis, bool scheduledCycle = true)
    {
        var violation = CheckRange(reading, min, max);
        var protectedFromEnvironment = effective.AppliedSelectorState && effective.SleepWithoutWater;
        if (violation is not { } sample || protectedFromEnvironment)
            return (violation, 0f);

        // Cryoxadone, compost and species initialization use forced care ticks.
        // Retain their original flat penalty, not additional elapsed-exposure
        // damage on top of each rapid care action. Sleep protects either path.
        if (!scheduledCycle)
            return (violation, damage);

        // Keep the full native base penalty for mild deviations and increase it
        // smoothly with absolute deviation in K or kPa. Default heat caps at 6
        // and pressure at 6.5 HP; their combined ordinary loss is capped above.
        var (mild, span, extra) = axis == StressAxis.Temperature
            ? (2f, 38f, 2f)
            : (5f, 70f, 2.25f);
        var deviation = MathF.Abs(sample.Reading - sample.Limit);
        var severity = Math.Clamp((deviation - mild) / span, 0f, 1f);
        return (violation, damage * (1f + extra * severity));
    }

    private static AnalyzerViolation? CheckRange(float reading, float min, float max)
    {
        if (reading < min)
            return new AnalyzerViolation(reading, min);

        return reading > max ? new AnalyzerViolation(reading, max) : null;
    }
}
