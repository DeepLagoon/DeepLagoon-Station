using System.Linq;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.EntityEffects;
using JetBrains.Annotations;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Serialization.Manager;

namespace Content.Shared.Botany.Systems;

/// <summary>
/// Handles plant mutations, including random mutation effects, crossbreeding, and
/// inheritance of plant properties and traits from pollen.
/// </summary>
public sealed partial class PlantMutationSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        _chemicalsQuery = GetEntityQuery<PlantChemicalsComponent>();
        _plantQuery = GetEntityQuery<PlantComponent>();
    }

    [Dependency] private INetManager _net = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private PlantChemicalsSystem _speciesChemistry = default!;
    [Dependency] private PlantTraySystem _plantTray = default!;
    [Dependency] private SharedEntityEffectsSystem _entityEffects = default!;

     private EntityQuery<PlantChemicalsComponent> _chemicalsQuery;
     private EntityQuery<PlantComponent> _plantQuery;

    /// <summary>
    /// For each mutation table, go through each mutation.
    /// For each random mutation, see if it occurs on this plant this check.
    /// </summary>
    [PublicAPI]
    public void CheckRandomMutations(Entity<PlantComponent?> ent, ProtoId<RandomPlantMutationListPrototype> mutationTableId, float severity)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        var mutationTable = ProtoMan.Index(mutationTableId);
        foreach (var mutation in mutationTable.Mutations)
        {
            var triggers = 0;
            while (mutation.BaseOdds * severity > triggers) // If the odds are greater than one, potentially trigger the mutation multiple times
            {
                var odds = mutation.BaseOdds * severity - triggers;
                triggers++;
                if (Random(Math.Min(odds, 1.0f)))
                {
                    if (mutation.AppliesToPlant)
                        _entityEffects.TryApplyEffect(ent, mutation.Effect);

                    // Stat adjustments do not persist by being an attached effect, they just change the stat.
                    if (mutation.Persists)
                        UpdatePersistedMutation(ent.Comp.Mutations, mutation, mutationTable.ID == "RandomPlantMutations");

                    // Roll only after actual successful ordinary mutation events, not
                    // every tick or per unit of severity. Never recreate a lost reagent.
                    if (mutationTable.ID == "RandomPlantMutations" &&
                        PlantChemistryMutationRules.RareDeletion(_random.Next) &&
                        !TerminatingOrDeleted(ent.Owner) && !EntityManager.IsQueuedForDeletion(ent.Owner) &&
                        _chemicalsQuery.TryComp(ent.Owner, out var chemistry) && chemistry.Chemicals.Count > 0)
                    {
                        var ids = chemistry.Chemicals.Keys.ToArray();
                        chemistry.Chemicals.Remove(ids[_random.Next(ids.Length)]);
                        Dirty(ent.Owner, chemistry);
                    }
                }
            }
        }

        var ev = new PlantMutationsChangedEvent(ent.Owner);
        RaiseLocalEvent(ref ev);
    }

    public static void UpdatePersistedMutation(List<RandomPlantMutation> mutations,
        RandomPlantMutation mutation, bool ordinary)
    {
        if (!mutation.Persists)
            return;
        // Slippery produce is a persisted effect, unlike other negative component
        // traits. The native add-only behaviour cannot remove it without this toggle.
        if (ordinary && mutation.Name == "Slippery" && mutations.RemoveAll(m => m.Name == mutation.Name) > 0)
            return;
        if (mutations.All(m => m.Name != mutation.Name))
            mutations.Add(mutation);
    }

    /// <summary>
    /// Replaces the current plant species with a new one from prototype,
    /// preserving lifecycle state.
    /// </summary>
    [PublicAPI]
    public void SpeciesChange(Entity<PlantDataComponent?> oldPlant, EntProtoId newPlantProto)
    {
        if (!Resolve(oldPlant, ref oldPlant.Comp, false) || TerminatingOrDeleted(oldPlant.Owner) ||
            EntityManager.IsQueuedForDeletion(oldPlant.Owner) ||
            _plant.TryGetTray(oldPlant.Owner, out var sourceTray) && sourceTray.Comp.PlantEntity != oldPlant.Owner)
            return;

        if (oldPlant.Comp.MutationPrototypes.Count == 0)
            return;

        if (!_net.IsServer)
            return;

        var sourceProto = MetaData(oldPlant.Owner).EntityPrototype;
        if (sourceProto == null || !oldPlant.Comp.MutationPrototypes.Contains(newPlantProto))
            return;

        var newPlantUid = SpawnAtPosition(newPlantProto, Transform(oldPlant.Owner).Coordinates);
        // Keep the native chronology/pending harvest, not selector state or a
        // copied source-species genome. All routes project onto the target template.
        if (TryComp<PlantHolderComponent>(oldPlant.Owner, out var oldHolder))
            CopyComp(oldPlant.Owner, newPlantUid, oldHolder);
        ApplySpeciesTransitionGenetics(oldPlant.Owner, new EntProtoId(sourceProto.ID), newPlantUid, newPlantProto);

        if (_plant.TryGetTray(oldPlant.Owner, out var trayEnt))
            _plantTray.PlantingPlantInTray(trayEnt.AsNullable(), newPlantUid);
        else
            _plant.PlantingPlant(newPlantUid);

        // Transfer any pending crop before the new species can attempt a self-harvest.
        var ev = new PlantSpeciesChangedEvent(oldPlant.Owner, newPlantUid, newPlantProto);
        RaiseLocalEvent(ref ev);
        _plant.ForceUpdate(newPlantUid);
        QueueDel(oldPlant);
    }

    /// <summary>
    /// Combines mutations from the pollen and target plants.
    /// </summary>
    [PublicAPI]
    public void CrossMutations(EntityUid pollenPlant, EntProtoId? pollenProtoId, EntityUid targetPlant)
    {
        if (!_botany.TryGetPlantComponent<PlantComponent>(pollenPlant, pollenProtoId, out var pollenCore) ||
            !_plantQuery.TryComp(targetPlant, out var targetCore))
            return;

        // LINQ Explanation
        // For the list of mutation effects on both plants, use a 50% chance to pick each one.
        // Union all of the chosen mutations into one list, and pick ones with a Distinct (unique) name.
        targetCore.Mutations = targetCore.Mutations.Where(_ => Random(0.5f)).Union(pollenCore.Mutations.Where(_ => Random(0.5f))).DistinctBy(m => m.Name).ToList();

        // Hybrids have a high chance of being seedless. Balances very
        // effective hybrid crossings.
        if (pollenProtoId != null
            && pollenProtoId != MetaData(targetPlant).EntityPrototype?.ID
            && Random(0.7f))
        {
            EnsureComp<PlantTraitSeedlessComponent>(targetPlant);
        }
    }

    /// <summary>
    /// Combines chemical properties from the pollen and target plants.
    /// </summary>
    [PublicAPI]
    public void CrossChemicals(EntityUid uid, ref Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> val, Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> other)
    {
        // Go through chemicals from the pollen in swab
        foreach (var otherChem in other)
        {
            if (otherChem.Value.SpeciesOnly != null)
                continue;
            // if both have same chemical, randomly pick potency ratio from the two.
            if (val.TryGetValue(otherChem.Key, out var value))
            {
                if (value.SpeciesOnly == null && Random(0.5f))
                {
                    // Inherent describes this reagent's origin in the receiving
                    // lineage, not the pollen's. Copy dose/baseline, not provenance.
                    var inherited = otherChem.Value;
                    inherited.Inherent = value.Inherent;
                    val[otherChem.Key] = inherited;
                }
            }
            // if target plant doesn't have this chemical, has 50% chance to add it.
            else
            {
                if (Random(0.5f))
                {
                    var fixedChem = otherChem.Value;
                    fixedChem.Inherent = false;
                    val.Add(otherChem.Key, fixedChem);
                }
            }
        }

        // if the target plant has chemical that the pollen in swab does not, 50% chance to remove it.
        foreach (var thisChem in val)
        {
            if (!other.ContainsKey(thisChem.Key) && thisChem.Value.SpeciesOnly == null)
            {
                if (Random(0.5f))
                {
                    if (val.Count > 1)
                    {
                        val.Remove(thisChem.Key);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Combines gas properties from the pollen and target plants.
    /// </summary>
    [PublicAPI]
    public void CrossGasses(EntityUid uid, ref Dictionary<Gas, float> val, Dictionary<Gas, float> other)
    {
        // Go through gasses from the pollen in swab
        foreach (var otherGas in other)
        {
            // if both have same gas, randomly pick ammount from the two.
            if (val.TryGetValue(otherGas.Key, out var value))
            {
                val[otherGas.Key] = Random(0.5f) ? otherGas.Value : value;
            }
            // if target plant doesn't have this gas, has 50% chance to add it.
            else
            {
                if (Random(0.5f))
                {
                    val.Add(otherGas.Key, otherGas.Value);
                }
            }
        }
        // if the target plant has gas that the pollen in swab does not, 50% chance to remove it.
        foreach (var thisGas in val)
        {
            if (!other.ContainsKey(thisGas.Key))
            {
                if (Random(0.5f))
                {
                    val.Remove(thisGas.Key);
                }
            }
        }
    }

    /// <summary>
    /// Selects a floating value from the plant or pollen.
    /// </summary>
    [PublicAPI]
    public void CrossFloat(ref float val, float other)
    {
        val = Random(0.5f) ? val : other;
    }

    /// <summary>
    /// Selects an integer value from the plant or pollen.
    /// </summary>
    [PublicAPI]
    public void CrossInt(ref int val, int other)
    {
        val = Random(0.5f) ? val : other;
    }

    /// <summary>
    /// Selects a Boolean value from the plant or pollen.
    /// </summary>
    [PublicAPI]
    public void CrossBool(ref bool val, bool other)
    {
        val = Random(0.5f) ? val : other;
    }

    /// <summary>
    /// Crosses plant trait components from pollen to the target plant.
    /// </summary>
    [PublicAPI]
    public void CrossTrait(EntityUid val, EntityUid pollenData)
    {
        foreach (var component in AllComps(pollenData))
        {
            if (component is not PlantTraitsComponent)
                continue;

            if (HasComp(val, component.GetType()))
                continue;

            if (Random(0.5f))
                AddComp(val, _serialization.CreateCopy(component, notNullableOverride: true));
        }
    }

    private bool Random(float p)
    {
        // TODO: A reliable method for PredictedRandom in the engine is needed.
        if (!_net.IsServer)
            return false;

        return _random.Prob(p);
    }
}
