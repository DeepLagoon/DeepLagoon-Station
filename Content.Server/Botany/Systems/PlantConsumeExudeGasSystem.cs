using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Systems;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantConsumeExudeGasSystem : SharedPlantConsumeExudeGasSystem
{
    public override void Initialize()
    {
        base.Initialize();
        // Growth updates dormancy using the post-consumption resources and current atmospheric flags.
        SubscribeLocalEvent<PlantConsumeExudeGasComponent, PlantGrowEvent>(OnPlantGrow, after: [typeof(PlantGrowthSystem)]);
    }

    [Dependency] private AtmosphereSystem _atmosphere = default!;
    [Dependency] private PlantHolderSystem _plantHolder = default!;

    private void OnPlantGrow(Entity<PlantConsumeExudeGasComponent> ent, ref PlantGrowEvent args)
    {
        // Forced care (compost, reagents or a species change) does not advance the gas factory clock.
        if (!args.ScheduledCycle)
            return;

        if (!TryComp<PlantComponent>(ent.Owner, out var plant)
            || !TryComp<PlantHolderComponent>(ent.Owner, out var plantHolder)
            || plantHolder.Dead || EntityManager.IsQueuedForDeletion(ent.Owner))
            return;

        // A dormant plant does not metabolize/exude gas. The same scheduled
        // cycle that restores suitable conditions can resume normal exchange,
        // without earning any production for the time spent asleep.
        if (CompOrNull<PlantDormancyComponent>(ent.Owner)?.Sleeping == true)
        {
            if (plantHolder.MissingGas)
            {
                plantHolder.MissingGas = false;
                Dirty(ent.Owner, plantHolder);
            }
            return;
        }

        var environment = _atmosphere.GetContainingMixture(ent.Owner, true, true) ?? GasMixture.SpaceGas;

        // Consume Gasses. Uptake and starvation damage are independent of emission.
        var missingGas = 0;
        if (ent.Comp.ConsumeGasses.Count > 0)
        {
            foreach (var (gas, amount) in ent.Comp.ConsumeGasses)
            {
                if (environment.GetMoles(gas) < amount)
                {
                    missingGas++;
                    continue;
                }

                environment.AdjustMoles(gas, -amount);
            }
        }

        var missing = missingGas > 0;
        if (plantHolder.MissingGas != missing)
        {
            plantHolder.MissingGas = missing;
            Dirty(ent.Owner, plantHolder);
        }
        if (missing)
            _plantHolder.AdjustsHealth(ent.Owner, -missingGas);

        // A required gas must actually be available. A lethal deficit (or other
        // damage in this cycle) must also never earn one final emission.
        if (missing || plantHolder.Dead || plantHolder.Health <= 0f ||
            TerminatingOrDeleted(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner))
            return;

        // Exude Gasses.
        var exudeCount = ent.Comp.ExudeGasses.Count;
        if (exudeCount > 0)
        {
            // Growth has already consumed this cycle's water/nutrients. Use exactly
            // its native starvation thresholds, including zero effective consumption.
            // A species with no soil-growth component does not acquire a feeding need.
            if (HasComp<PlantGrowthComponent>(ent.Owner) &&
                (!TryComp<PlantTrayComponent>(args.Tray, out var tray) || tray.PlantEntity != ent.Owner ||
                 !(tray.WaterLevel > SelectorEnvironmentRules.WaterStarvationThreshold && tray.NutritionLevel > 5f)))
                return;

            foreach (var (gas, amount) in ent.Comp.ExudeGasses)
            {
                environment.AdjustMoles(gas,
                    GetExudedAmount(gas, amount, plant.Potency, exudeCount));
            }
        }

        Dirty(ent);
    }
}
