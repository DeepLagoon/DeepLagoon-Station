using System.Linq;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Systems;

public sealed partial class PlantMutationSystem
{
    [Dependency] private BotanySnapshotSystem _snapshotGenetics = default!;
    /// <summary>Project inherited ordinary changes onto a fresh destination
    /// prototype. Never copy a selector map, lifecycle, readiness, transient
    /// clocks, synthesized curves or an old species-bound reagent into it.</summary>
    public void ApplySpeciesTransitionGenetics(EntityUid? source, EntProtoId sourceSpecies,
        EntityUid target, EntProtoId targetSpecies)
    {
        if (!_net.IsServer)
            return;

        if (source is { } old && old != target)
        {
            void Overlay<T>(Action<T, T, T> apply) where T : Component, new()
            {
                if (!TryComp<T>(old, out var actual) ||
                    !_botany.TryGetPlantComponent<T>(null, sourceSpecies, out var baseline) ||
                    !TryComp<T>(target, out var destination))
                    return;

                apply(actual, baseline, destination);
                Dirty(target, destination);
            }

            // Only deviations from the source species' stock values are ordinary
            // acquired genes. Unchanged fields keep the new species' own defaults.
            Overlay<PlantComponent>((actual, baseline, dest) =>
            {
                if (actual.Endurance != baseline.Endurance) dest.Endurance = actual.Endurance;
                if (actual.Yield != baseline.Yield) dest.Yield = actual.Yield;
                if (actual.Lifespan != baseline.Lifespan) dest.Lifespan = actual.Lifespan;
                if (actual.Maturation != baseline.Maturation) dest.Maturation = actual.Maturation;
                if (actual.Production != baseline.Production) dest.Production = actual.Production;
                if (actual.Potency != baseline.Potency) dest.Potency = actual.Potency;
                foreach (var m in actual.Mutations)
                {
                    if (baseline.Mutations.Any(x => x.Name == m.Name) || dest.Mutations.Any(x => x.Name == m.Name))
                        continue;
                    dest.Mutations.Add(_serialization.CreateCopy(m, notNullableOverride: true));
                }
            });
            Overlay<PlantGrowthComponent>((actual, baseline, dest) =>
            {
                if (actual.WaterConsumption != baseline.WaterConsumption) dest.WaterConsumption = actual.WaterConsumption;
                if (actual.NutrientConsumption != baseline.NutrientConsumption) dest.NutrientConsumption = actual.NutrientConsumption;
            });
            Overlay<PlantHarvestComponent>((actual, baseline, dest) =>
            {
                if (actual.HarvestRepeat != baseline.HarvestRepeat) dest.HarvestRepeat = actual.HarvestRepeat;
            });
            Overlay<PlantAtmosphericComponent>((actual, baseline, dest) =>
            {
                if (actual.LowHeatTolerance != baseline.LowHeatTolerance) dest.LowHeatTolerance = actual.LowHeatTolerance;
                if (actual.HighHeatTolerance != baseline.HighHeatTolerance) dest.HighHeatTolerance = actual.HighHeatTolerance;
                if (actual.LowPressureTolerance != baseline.LowPressureTolerance) dest.LowPressureTolerance = actual.LowPressureTolerance;
                if (actual.HighPressureTolerance != baseline.HighPressureTolerance) dest.HighPressureTolerance = actual.HighPressureTolerance;
            });
            Overlay<PlantToxinsComponent>((actual, baseline, dest) =>
            {
                if (actual.ToxinsTolerance != baseline.ToxinsTolerance) dest.ToxinsTolerance = actual.ToxinsTolerance;
                if (actual.ToxinUptakeDivisor != baseline.ToxinUptakeDivisor) dest.ToxinUptakeDivisor = actual.ToxinUptakeDivisor;
            });
            Overlay<PlantWeedPestComponent>((actual, baseline, dest) =>
            {
                if (actual.WeedTolerance != baseline.WeedTolerance) dest.WeedTolerance = actual.WeedTolerance;
                if (actual.PestTolerance != baseline.PestTolerance) dest.PestTolerance = actual.PestTolerance;
            });

            Overlay<PlantConsumeExudeGasComponent>((actual, baseline, dest) =>
            {
                OverlayGas(actual.ConsumeGasses, baseline.ConsumeGasses, dest.ConsumeGasses);
                OverlayGas(actual.ExudeGasses, baseline.ExudeGasses, dest.ExudeGasses);
            });

            // Unlike a partial seed-stat snapshot, a complete source genome
            // also records REMOVED intrinsic traits. Keep that ordinary
            // deviation when the destination normally has the same trait.
            if (_snapshotGenetics.HasCompleteGenetics(old) && ProtoMan.TryIndex(sourceSpecies, out var sourceTemplate))
            {
                foreach (var entry in sourceTemplate.Components.Values)
                {
                    if (entry.Component is not PlantTraitsComponent trait)
                        continue;
                    var type = trait.GetType();
                    if (!HasComp(old, type) && HasComp(target, type))
                        RemComp(target, type);
                }
            }

            // Preserve a gained debuff or trait without dragging an intrinsic
            // trait to another species. Only the data owned by live source is copied.
            foreach (var component in AllComps(old).OfType<PlantTraitsComponent>())
            {
                if (!ProtoMan.TryIndex(sourceSpecies, out var proto) ||
                    proto.Components.Values.Any(c => c.Component.GetType() == component.GetType()))
                    continue;
                if (AllComps(target).Any(c => c.GetType() == component.GetType()))
                    continue;
                CopyComp(old, target, component);
            }

            if (TryComp<PlantChemicalsComponent>(old, out var oldChem) && !oldChem.SynthesisLocked &&
                TryComp<PlantChemicalsComponent>(target, out var newChem) &&
                _botany.TryGetPlantComponent<PlantChemicalsComponent>(null, sourceSpecies, out var oldTemplate))
            {
                foreach (var (id, q) in oldChem.Chemicals)
                {
                    if (q.SpeciesOnly != null || q.SynthesisTerms != null)
                        continue;
                    var inDestination = newChem.Chemicals.TryGetValue(id, out var to);
                    if (inDestination && to.SpeciesOnly != null)
                        continue;

                    // An acquired ordinary reagent survives; an inherent
                    // source-only reagent never becomes a free species transfer.
                    if (!q.Inherent || inDestination && oldTemplate.Chemicals.TryGetValue(id, out var from)
                        && from.SpeciesOnly == null && !q.Equals(from))
                        newChem.Chemicals[id] = q;
                }
                Dirty(target, newChem);
            }
        }

        // Configure the target lineage exactly once, after all ordinary inheritance.
        _speciesChemistry.EnsureSpeciesVariant(target, targetSpecies);
    }

    private static void OverlayGas(Dictionary<Gas, float> actual, Dictionary<Gas, float> baseline,
        Dictionary<Gas, float> target)
    {
        foreach (var (gas, amount) in actual)
            if (!baseline.TryGetValue(gas, out var old) || old != amount)
                target[gas] = amount;
        foreach (var gas in baseline.Keys)
            if (!actual.ContainsKey(gas))
                target.Remove(gas);
    }
}
