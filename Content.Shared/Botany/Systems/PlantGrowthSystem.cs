using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Random.Helpers;
using JetBrains.Annotations;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Shared.Botany.Systems;

/// <summary>
/// Handles baseline plant progression each growth tick: aging, resource consumption,
/// simple viability checks.
/// </summary>
public sealed partial class PlantGrowthSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        _holderQuery = GetEntityQuery<PlantHolderComponent>();
        _trayQuery = GetEntityQuery<PlantTrayComponent>();
        SubscribeLocalEvent<PlantGrowthComponent, PlantCrossPollinateEvent>(OnCrossPollinate);
        SubscribeLocalEvent<PlantGrowthComponent, PlantGrowEvent>(OnPlantGrow, before: [typeof(PlantHarvestSystem)]);
    }

    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private PlantMutationSystem _mutation = default!;
    [Dependency] private PlantHarvestSystem _plantHarvest = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private PlantHolderSystem _plantHolder = default!;
    [Dependency] private PlantTraySystem _plantTray = default!;

     private EntityQuery<PlantHolderComponent> _holderQuery;
     private EntityQuery<PlantTrayComponent> _trayQuery;

    private void OnCrossPollinate(Entity<PlantGrowthComponent> ent, ref PlantCrossPollinateEvent args)
    {
        if (!_botany.TryGetPlantComponent<PlantGrowthComponent>(args.PollenData, args.PollenProtoId, out var pollenData))
            return;

        _mutation.CrossFloat(ref ent.Comp.WaterConsumption, pollenData.WaterConsumption);
        _mutation.CrossFloat(ref ent.Comp.NutrientConsumption, pollenData.NutrientConsumption);
        Dirty(ent);
    }

    private void OnPlantGrow(Entity<PlantGrowthComponent> ent, ref PlantGrowEvent args)
    {
        var (plantUid, plantComp) = ent;
        var trayUid = args.Tray;

        if (!_trayQuery.TryComp(trayUid, out var trayComp))
            return;

        if (!_holderQuery.TryComp(plantUid, out var holder))
            return;

        var effective = args.Operational ?? _plant.GetOperationalStats(plantUid, publishGrowth: true);
        var waterUse = effective.WaterUse(plantComp.WaterConsumption);
        var nutrientUse = effective.NutrientUse(plantComp.NutrientConsumption);
        var random = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(plantUid));

        // TODO: There are too many magic numbers that don't really make sense to add to the component. Balance needs to be reworked
        // Advance plant age here.
        // Preserve the native random draw and SkipAging counter. A sleeping-capable
        // plant commits an age increment only after the native water-use draw.
        // All ordinary plants keep the original increment at this location.
        var advanceAge = false;
        if (holder.SkipAging > 0)
            _plantHolder.AdjustsSkipAging((plantUid, holder), -1);
        else if (random.Prob(0.8f))
        {
            if (effective.SleepWithoutWater)
                advanceAge = true;
            else
                _plantHolder.AdjustsAge((plantUid, holder), 1);
        }

        if (waterUse > 0 && trayComp.WaterLevel > 0 && random.Prob(0.75f))
            _plantTray.AdjustWater((trayUid, trayComp), -MathF.Max(0f, waterUse * trayComp.TrayConsumptionMultiplier));

        if (nutrientUse > 0 && trayComp.NutritionLevel > 0 && random.Prob(0.75f))
            _plantTray.AdjustNutrient((trayUid, trayComp), -MathF.Max(0f, nutrientUse * trayComp.TrayConsumptionMultiplier));

        // Use the very same post-consumption water snapshot for age and starvation,
        // including a cycle which consumes its way across the native threshold.
        var waterLevel = trayComp.WaterLevel;
        var sleeping = effective.AppliedSelectorState && effective.SleepWithoutWater &&
            PlantDormancyComponent.NeedsSleep(waterLevel, trayComp.NutritionLevel, holder.ImproperHeat, holder.ImproperPressure);
        TryComp<PlantDormancyComponent>(plantUid, out var clock);
        if (!effective.SleepWithoutWater && clock != null)
            RemComp<PlantDormancyComponent>(plantUid);
        else if (sleeping || clock != null)
        {
            clock ??= EnsureComp<PlantDormancyComponent>(plantUid);
            if (clock.Transition(sleeping, holder.Age))
            {
                if (!sleeping && !holder.ReadyForHarvest)
                {
                    holder.LastHarvest = holder.Age;
                    Dirty(plantUid, holder);
                }
                Dirty(plantUid, clock);
            }
        }
        // Only this growth/feeding handler stops. Independent damage handlers still run.
        if (sleeping)
            return;
        if (advanceAge)
            _plantHolder.AdjustsAge((plantUid, holder), 1);

        var healthMod = random.Next(1, 3);
        if (holder.SkipAging < 10)
        {
            // Make sure the plant is not thirsty.
            if (waterLevel > SelectorEnvironmentRules.WaterStarvationThreshold)
                _plantHolder.AdjustsHealth((plantUid, holder), effective.NaturalRecovery((random.Prob(0.35f) ? 1 : 0) * healthMod));
            else
            {
                _plantHarvest.AffectGrowth(plantUid, -1, effective);
                _plantHolder.AdjustsHealth((plantUid, holder), -healthMod);
            }

            if (trayComp.NutritionLevel > 5)
            {
                _plantHolder.AdjustsHealth((plantUid, holder), effective.NaturalRecovery((random.Prob(0.35f) ? 1 : 0) * healthMod));
            }
            else
            {
                _plantHarvest.AffectGrowth(plantUid, -1, effective);
                _plantHolder.AdjustsHealth((plantUid, holder), -healthMod);
            }
        }
    }

    /// <summary>
    /// Adjusts the water consumption of a plant.
    /// </summary>
    [PublicAPI]
    public void AdjustWaterConsumption(Entity<PlantGrowthComponent?> ent, float amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.WaterConsumption = MathF.Max(0f, ent.Comp.WaterConsumption + amount);
        Dirty(ent);
    }

    /// <summary>
    /// Adjusts the nutrient consumption of a plant.
    /// </summary>
    [PublicAPI]
    public void AdjustNutrientConsumption(Entity<PlantGrowthComponent?> ent, float amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.NutrientConsumption = MathF.Max(0f, ent.Comp.NutrientConsumption + amount);
        Dirty(ent);
    }
}
