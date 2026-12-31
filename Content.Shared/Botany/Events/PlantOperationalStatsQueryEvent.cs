using System;
using Content.Shared.Botany.Components;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Shared.Botany.Events;

public readonly record struct PlantOperationalStats(int Yield, float Potency,
    float Maturation, float Production, bool AppliedSelectorState,
    float? Lifespan = null, HarvestType? HarvestMode = null,
    float? WaterConsumption = null, float? NutrientConsumption = null, float? ToxinsTolerance = null,
    float? RecoveryMultiplier = null, float? TemperatureRangeBonusK = null, bool SleepWithoutWater = false)
{
    public static PlantOperationalStats Native(PlantComponent plant, PlantGrowthComponent? growth = null,
        PlantToxinsComponent? toxins = null, PlantHarvestComponent? harvest = null,
        PlantAtmosphericComponent? atmosphere = null) =>
        new(plant.Yield, plant.Potency, plant.Maturation, plant.Production, false, plant.Lifespan,
            harvest?.HarvestRepeat, growth?.WaterConsumption, growth?.NutrientConsumption, toxins?.ToxinsTolerance,
            growth is not null ? 1f : null,
            atmosphere is not null && SelectorEnvironmentRules.ReadNativeTemperatureRange(atmosphere.LowHeatTolerance, atmosphere.HighHeatTolerance).HasValue
                ? 0f : null);

    public PlantOperationalStats WithReplicatedGrowth(PlantSelectorGrowthProjectionComponent? projection)
        => projection is { Active: true } ? this with { Yield=projection.Yield,
            Maturation=projection.Maturation, Production=projection.Production, AppliedSelectorState=true,
            Lifespan=projection.Lifespan ?? Lifespan,
            HarvestMode=HarvestMode is null ? null : projection.HarvestMode ?? HarvestMode,
            WaterConsumption=WaterConsumption is null ? null : projection.WaterConsumption ?? WaterConsumption,
            NutrientConsumption=NutrientConsumption is null ? null : projection.NutrientConsumption ?? NutrientConsumption,
            ToxinsTolerance=ToxinsTolerance is null ? null : projection.ToxinsTolerance ?? ToxinsTolerance,
            RecoveryMultiplier=RecoveryMultiplier is null ? null : projection.RecoveryMultiplier ?? RecoveryMultiplier,
            TemperatureRangeBonusK=TemperatureRangeBonusK is null ? null : projection.TemperatureRangeBonusK ?? TemperatureRangeBonusK,
            SleepWithoutWater=WaterConsumption is not null && projection.SleepWithoutWater } : this;

    public bool IsImmature(int age) => age < Maturation;
    public bool ProductionElapsed(int age, int lastHarvestAge) => age-lastHarvestAge>Production;
    public int GrowthStage(int age,int growthStages)=>Math.Max(1,IsImmature(age)?(int)(age*growthStages/Maturation):growthStages);

    public bool IsOld(int age,float nativeLifespan)=>age > (Lifespan ?? nativeLifespan);
    public bool IsToxinDamage(float toxinLevel,float nativeTolerance)=>toxinLevel > (ToxinsTolerance ?? nativeTolerance);
    public float WaterUse(float native)=>WaterConsumption ?? native;
    public float NutrientUse(float native)=>NutrientConsumption ?? native;
    public HarvestType Harvest(HarvestType native)=>HarvestMode ?? native;
    public bool IsSleeping(float waterLevel) => AppliedSelectorState && SleepWithoutWater &&
        waterLevel <= SelectorEnvironmentRules.WaterStarvationThreshold;
    public float NaturalRecovery(float rolled) => SelectorEnvironmentRules.ScaleNaturalRecovery(rolled, RecoveryMultiplier);
    public (float Min, float Max) TemperatureRange(float min, float max) =>
        SelectorEnvironmentRules.ExpandTemperatureRange(min, max, TemperatureRangeBonusK);
}

[ByRefEvent]
public record struct PlantOperationalStatsQueryEvent(EntProtoId Prototype, PlantOperationalStats Stats);
