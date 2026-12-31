using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Random;
using Content.Shared.Random.Helpers;
using JetBrains.Annotations;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Random;
using Robust.Shared.Network;

namespace Content.Shared.Botany.Systems;

/// <summary>
/// Handles the chemicals of a plant.
/// </summary>
public sealed partial class PlantChemicalsSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantChemicalsComponent, PlantCrossPollinateEvent>(OnCrossPollinate);
    }

    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantMutationSystem _mutation = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _mutationRandom = default!;
    [Dependency] private INetManager _variantNet = default!;

    /// <summary>Bind the random recipe once for a fresh lineage. Same-species
    /// snapshots retain the marker even after chemical removal or synthesis.</summary>
    public void EnsureSpeciesVariant(EntityUid entity, EntProtoId species)
    {
        if (!_variantNet.IsServer || !TryComp<PlantChemicalsComponent>(entity, out var chemicals) ||
            chemicals.SpeciesVariant != null || chemicals.SynthesisLocked ||
            !_botany.TryGetPlantComponent<PlantChemicalsComponent>(null, species, out var template) ||
            template.VariantOptions.Count == 0)
            return;

        var choice = template.VariantOptions.ElementAt(_mutationRandom.Next(template.VariantOptions.Count));
        foreach (var id in template.VariantReplaces)
            chemicals.Chemicals.Remove(id);

        // A newly changed species may have acquired ordinary chemistry that
        // overlaps the variant pool. The new lineage rolls exactly one of that
        // pool, just as subsequent swabs cannot add another choice.
        foreach (var id in template.VariantOptions.Keys)
            chemicals.Chemicals.Remove(id);

        var quantity = choice.Value;
        quantity.SpeciesOnly = species;
        quantity.Inherent = true;
        chemicals.Chemicals[choice.Key] = quantity;
        chemicals.SpeciesVariant = choice.Key.Id;
        Dirty(entity, chemicals);
    }

    // Pure reversible chemistry assignment. Dirty only after the purchase seals.
    public sealed class SynthesisPlan
    {
        internal readonly EntityUid Owner;
        internal readonly PlantChemicalsComponent Component;
        internal readonly Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> Original;
        internal readonly Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> Expected;
        internal readonly Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> Next;

        internal SynthesisPlan(EntityUid owner, PlantChemicalsComponent component,
            Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> next)
        {
            Owner = owner;
            Component = component;
            Original = component.Chemicals;
            Expected = new(Original);
            Next = next;
        }
    }

    public SynthesisPlan? PrepareSynthesis(EntityUid owner, EntProtoId species, string selected)
    {
        if (!TryComp<PlantChemicalsComponent>(owner, out var component) ||
            component.SynthesisLocked || TerminatingOrDeleted(owner))
            return null;
        var entries = component.Chemicals.Select(pair => new RecipeEntry(pair.Key.Id, pair.Value, false)).ToArray();
        if (!SelectiveSynthesisCurve.TryCreate(entries, selected, out var curve) || curve == null)
            return null;
        return new(owner, component, new() { [new ProtoId<ReagentPrototype>(selected)] = curve.ToQuantity(species) });
    }

    public bool IsSynthesisCurrent(SynthesisPlan plan) =>
        !TerminatingOrDeleted(plan.Owner) && TryComp<PlantChemicalsComponent>(plan.Owner, out var current) &&
        ReferenceEquals(current, plan.Component) && !current.SynthesisLocked &&
        ReferenceEquals(current.Chemicals, plan.Original) && current.Chemicals.Count == plan.Expected.Count &&
        plan.Expected.All(entry => current.Chemicals.TryGetValue(entry.Key, out var q) && q.Equals(entry.Value));

    public bool TryApplySynthesis(SynthesisPlan plan)
    {
        if (!IsSynthesisCurrent(plan))
            return false;
        plan.Component.Chemicals = plan.Next;
        plan.Component.SynthesisLocked = true;
        return true;
    }

    public void RollbackSynthesis(SynthesisPlan plan)
    {
        if (TryComp<PlantChemicalsComponent>(plan.Owner, out var current) &&
            ReferenceEquals(current, plan.Component) && ReferenceEquals(current.Chemicals, plan.Next))
        {
            current.Chemicals = plan.Original;
            current.SynthesisLocked = false;
        }
    }

    public void PublishSynthesis(SynthesisPlan plan)
    {
        if (!TerminatingOrDeleted(plan.Owner) && TryComp<PlantChemicalsComponent>(plan.Owner, out var current) &&
            ReferenceEquals(current, plan.Component) && current.SynthesisLocked)
            Dirty(plan.Owner, current);
    }

    private void OnCrossPollinate(Entity<PlantChemicalsComponent> ent, ref PlantCrossPollinateEvent args)
    {
        if (!_botany.TryGetPlantComponent<PlantChemicalsComponent>(args.PollenData, args.PollenProtoId, out var pollenData))
            return;

        if (ent.Comp.SynthesisLocked || pollenData.SynthesisLocked)
            return;

        var donor = pollenData.Chemicals;
        if (ent.Comp.SpeciesVariant != null && MetaData(ent.Owner).EntityPrototype is { } species &&
            _botany.TryGetPlantComponent<PlantChemicalsComponent>(null, new EntProtoId(species.ID), out var template))
            donor = donor.Where(pair => !template.VariantOptions.ContainsKey(pair.Key) &&
                !template.VariantReplaces.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);

        _mutation.CrossChemicals(ent, ref ent.Comp.Chemicals, donor);
        Dirty(ent);
    }

    public void AddWasteChemical(Entity<PlantChemicalsComponent?> ent,
        IReadOnlyList<ProtoId<WeightedRandomFillSolutionPrototype>> tables)
    {
        if (!Resolve(ent, ref ent.Comp, false) || ent.Comp.SynthesisLocked)
            return;
        var allowed = tables.SelectMany(table => ProtoMan.Index(table).Fills)
            .SelectMany(fill => fill.Reagents)
            .Where(id => ProtoMan.TryIndex<ReagentPrototype>(id, out var reagent) && !reagent.Abstract).Select(id => id.Id);
        var existing = ent.Comp.Chemicals.Keys.Select(id => id.Id).ToHashSet(StringComparer.Ordinal);
        var selected = PlantChemistryMutationRules.ChooseAbsent(allowed, existing, _mutationRandom.Next);
        if (selected == null)
            return;
        ent.Comp.Chemicals.Add(selected, PlantChemistryMutationRules.CreateWaste(
            _mutationRandom.Next(1, 5), _mutationRandom.Next(30, 101)));
        Dirty(ent);
    }

    public void ImproveFoodMinimum(Entity<PlantChemicalsComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;
        var eligible = ent.Comp.Chemicals.Where(pair =>
            PlantChemistryMutationRules.IsFood(pair.Key.Id) && pair.Value.Min < pair.Value.Max)
            .Select(pair => pair.Key).ToArray();
        if (eligible.Length == 0)
            return;
        var id = eligible[_mutationRandom.Next(eligible.Length)];
        var quantity = ent.Comp.Chemicals[id];
        var improved = PlantChemistryMutationRules.ImproveFoodMinimum(quantity);
        if (improved.Equals(quantity))
            return;
        ent.Comp.Chemicals[id] = improved;
        Dirty(ent);
    }

    public void AdjustExistingChemical(Entity<PlantChemicalsComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false) || ent.Comp.Chemicals.Count == 0)
            return;
        var keys = ent.Comp.Chemicals.Keys.ToArray();
        var id = keys[_mutationRandom.Next(keys.Length)];
        if (MetaData(ent.Owner).EntityPrototype is { } prototype)
        {
            var attempt = new PlantExistingChemicalMutationAttemptEvent(prototype.ID, id);
            RaiseLocalEvent(ent.Owner, ref attempt);
            if (attempt.Cancelled)
                return;
        }
        var original = ent.Comp.Chemicals[id];
        var changed = PlantChemistryMutationRules.Adjust(original, _mutationRandom.Next(3), _mutationRandom.Prob(.5f));
        if (changed.Equals(original))
            return;
        ent.Comp.Chemicals[id] = changed;
        Dirty(ent);
    }

    /// <summary>
    /// Adds a random chemical to the plant chemicals.
    /// </summary>
    [PublicAPI]
    public void MutateRandomChemical(Entity<PlantChemicalsComponent?> ent, IReadOnlyList<ProtoId<WeightedRandomFillSolutionPrototype>> randomChemTables)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        var totalWeight = 0f;
        foreach (var table in randomChemTables)
        {
            foreach (var fill in ProtoMan.Index(table).Fills)
            {
                totalWeight += fill.Weight;
            }
        }

        if (totalWeight <= 0f)
            return;

        var random = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(ent));
        var selectedWeight = random.NextFloat() * totalWeight;
        var accumulatedWeight = 0f;
        WeightedRandomFillSolutionPrototype? selectedTable = null;

        foreach (var table in randomChemTables)
        {
            var tableProto = ProtoMan.Index(table);
            foreach (var fill in tableProto.Fills)
            {
                accumulatedWeight += fill.Weight;
            }

            if (accumulatedWeight > selectedWeight)
            {
                selectedTable = tableProto;
                break;
            }
        }

        if (selectedTable == null)
            return;

        var (chemicalId, quantity) = selectedTable.Pick(random);
        if (ent.Comp.SynthesisLocked && !ent.Comp.Chemicals.ContainsKey(chemicalId))
            return;

        var amount = FixedPoint2.Max(random.NextFloat(0f, 1f) * quantity, FixedPoint2.Epsilon);
        var seedChemQuantity = new PlantChemQuantity();
        if (ent.Comp.Chemicals.TryGetValue(chemicalId, out var value))
        {
            // The ordinary weighted roll already chose an existing reagent and amount.
            // Stability can cancel this quantity mutation only. No reroll and no alteration
            // of the new-reagent branch, the mutation table, or existing genetic fields.
            if (MetaData(ent.Owner).EntityPrototype is { } prototype)
            {
                var attempt = new PlantExistingChemicalMutationAttemptEvent(prototype.ID, chemicalId);
                RaiseLocalEvent(ent.Owner, ref attempt);
                if (attempt.Cancelled)
                    return;
            }

            if (ent.Comp.SynthesisLocked)
                seedChemQuantity = value;
            seedChemQuantity.SpeciesOnly = value.SpeciesOnly;
            seedChemQuantity.Min = value.Min;
            seedChemQuantity.Max = value.Max + amount;
        }
        else
        {
            //Set the minimum to a fifth of the quantity to give some level of bad luck protection
            seedChemQuantity.Min = FixedPoint2.Clamp(quantity / 5f, FixedPoint2.Epsilon, 1f);
            seedChemQuantity.Max = seedChemQuantity.Min + amount;
            seedChemQuantity.Inherent = false;
        }

        var potencyDivisor = 100f / seedChemQuantity.Max;
        seedChemQuantity.PotencyDivisor = (float)potencyDivisor;
        ent.Comp.Chemicals[chemicalId] = seedChemQuantity;
        Dirty(ent);
    }
}
