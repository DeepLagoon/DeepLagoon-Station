using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

/// <summary>Server-only derived fruit output, parallel to the operational stats query. Never
/// modifies a hidden or live genotype. Pending crop snapshots use their own learned map and recipe.</summary>
public sealed partial class PlantSelectorChemistrySystem : EntitySystem
{
    [Dependency] private PlantSelectorMapSystem _map = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private HarvestLimitSystem _harvest = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorStateComponent, PlantOperationalChemistryQueryEvent>(OnChemistry);
        SubscribeLocalEvent<PlantSelectorStateComponent, PlantAnalyzerChemistryForecastEvent>(OnAnalyzerChemistry);
    }

    private void OnAnalyzerChemistry(Entity<PlantSelectorStateComponent> ent, ref PlantAnalyzerChemistryForecastEvent args)
    {
        if (args.Amounts != null || TerminatingOrDeleted(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner))
            return;

        // The real harvest reader deliberately rejects dead plants and anonymous snapshots.
        // Stress is observed only for a currently ready plant in its real tray. This forecast
        // describes the current genotype, not a frozen pending crop or a stored fruit.
        var query = new PlantOperationalChemistryQueryEvent(args.Prototype, args.OperationalPotency,
            _harvest.ReadCompletedHarvests(ent.Owner), _harvest.ReadModerateToxins(ent.Owner));
        OnChemistry(ent, ref query);
        args.Amounts = query.Amounts;
    }

    private void OnChemistry(Entity<PlantSelectorStateComponent> ent, ref PlantOperationalChemistryQueryEvent args)
    {
        if (args.Amounts != null || TerminatingOrDeleted(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner) ||
            ent.Comp.OwnedNodes is not { Count: > 1 } || ent.Comp.SpeciesId != args.Prototype.Id ||
            // This query belongs to an actual cloned recipe, not a prototype fallback.
            !HasComp<PlantChemicalsComponent>(ent.Owner) ||
            MetaData(ent.Owner).EntityPrototype is { } actual && actual.ID != args.Prototype.Id ||
            !_map.TryGetMap(args.Prototype.Id, out var map) || map.RoundSeed != ent.Comp.RoundSeed)
            return;

        try
        {
            if (!GameGenomeAdapter.TryRead(_botany, EntityManager, ent.Owner, args.Prototype, out var baseline) ||
                baseline == null)
                return;
            args.Amounts = Resolve(baseline, ent.Comp, map, args.OperationalPotency, args.PriorHarvests, args.ModerateToxins);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            // Invalid/corrupted data never produces an aggregate bonus.
        }
    }

    public static IReadOnlyList<PlantChemistryAmount>? Resolve(GameGenomeBaseline baseline,
        PlantSelectorStateComponent state, GenomeMap map, float operationalPotency, int? priorHarvests = null, bool? moderateToxins = null)
    {
        if (baseline.Recipe == null || baseline.SpeciesId != map.SpeciesId ||
            state.RoundSeed != map.RoundSeed || state.SpeciesId != map.SpeciesId ||
            state.OwnedNodes is not { Count: > 1 } || state.OwnedNodes.Count > map.Nodes.Count ||
            state.OwnedNodes.Any(string.IsNullOrEmpty) || !float.IsFinite(operationalPotency) || priorHarvests < 0 ||
            GenomePurchase.QuotePlan(map, state.OwnedNodes, [], BigInteger.Zero).Error != PurchaseError.Empty)
            return null;

        // A real harvested crop supplies its frozen prior-completed count.
        // Unknown history remains pending, while ordinary aggregate nodes still apply.
        if (!map.Nodes.Any(node => state.OwnedNodes.Contains(node.Id) && node.PropertyId is { } id &&
            EffectCatalog.ById.TryGetValue(id, out var effect) && effect.Terms.Any(term =>
                (!term.NeedsGameplayHook || moderateToxins == true && SelectorStressRules.Supports(id, term)) &&
                (term.Operation != EffectOp.HarvestLinear || priorHarvests.HasValue) &&
                term.Target is EffectTarget.ExistingSubstances or EffectTarget.ExistingFoodSubstances or
                    EffectTarget.ExistingOtherSubstances)))
            return null;

        try
        {
            var forecast = GameGenomeAdapter.Forecast(baseline, map, LearnedGenome.ForMap(map, state.OwnedNodes, state.HarvestSingleOverride, state.HarvestModeOverride), priorHarvests, moderateToxins);
            if (forecast.IgnoredStaleSelection || forecast.ChemistryAllocationUnavailable ||
                forecast.AllocatedReagents == null || (float)forecast.Projected.Potency != operationalPotency)
                return null;

            return Array.AsReadOnly(forecast.AllocatedReagents.Select(r =>
                new PlantChemistryAmount(new ProtoId<ReagentPrototype>(r.Id), r.Amount)).ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }
}
