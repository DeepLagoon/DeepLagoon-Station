using System.Linq;
using Content.Shared.Botany.Items.Components;
using Content.Server.Materials.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Power.EntitySystems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Storage; // Ronstation
using Content.Shared.Storage.Components; // Ronstation
using Robust.Server.Audio;

namespace Content.Server.Materials;

public sealed partial class ProduceMaterialExtractorSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private MaterialStorageSystem _materialStorage = default!;
    [Dependency] private SharedSolutionContainerSystem _solutionContainer = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private FoodFreshnessSystem _freshness = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<ProduceMaterialExtractorComponent, AfterInteractUsingEvent>(OnInteractUsing);
    }

    private void OnInteractUsing(Entity<ProduceMaterialExtractorComponent> ent, ref AfterInteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!this.IsPowered(ent, EntityManager))
            return;

        // Ronstation PR#323: If we've managed to extract something from whatever we're using on the biogenerator, play audio
        if (TryExtractFromProduce(ent, args.Used, args.User) || TryInsertFromStorage(ent, args.Used, args.User))
            _audio.PlayPvs(ent.Comp.ExtractSound, ent);
            args.Handled = true;
    }

    // Ronstation PR#323: The old function, crammed into a boolean function to register whether we should play the audio/set the handled args
    private bool TryExtractFromProduce(Entity<ProduceMaterialExtractorComponent> ent, EntityUid used, EntityUid user)
    {
        // Freshness and pending deletion must agree with the grinder, eating and seed extraction.
        // A bag can still contain a fruit already credited earlier this tick.
        if (!_freshness.CanUseIngredient(used) || !TryComp<ProduceComponent>(used, out var produce))
            return false;

        if (!_solutionContainer.TryGetSolution(used, produce.TargetSolution, out var solution))
            return false;

        // Can produce even have fractional amounts? Does it matter if they do?
        // Questions man was never meant to answer.
        var matAmount = solution.Value.Comp.Solution.Contents
            .Where(r => ent.Comp.ExtractionReagents.Contains(r.Reagent.Prototype))
            .Sum(r => r.Quantity.Float());

        var changed = (int)matAmount;

        if (changed == 0)
        {
            _popup.PopupEntity(Loc.GetString("material-extractor-comp-wrongreagent", ("used", used)), user, user);
            return false;
        }

        // Do not destroy the ingredient if full or otherwise unable to accept biomass.
        if (!_materialStorage.TryChangeMaterialAmount(ent, ent.Comp.ExtractedMaterial, changed))
            return false;

        QueueDel(used);
        
        return true;
    }

    //Ronstation PR#323
    private bool TryInsertFromStorage(Entity<ProduceMaterialExtractorComponent> ent, EntityUid used, EntityUid user)
    {
        // If there's no storage component, ollie out of this function
        if (!TryComp<StorageComponent>(used, out var storage))
            return false;
        // We don't need to iterate through all the items if there are no items
        if (storage.StoredItems.Count == 0)
            return false;

        bool hasInserted = false;
        // Run TryExtractFromProduce on every item in storage
        foreach (var (item, _location) in storage.StoredItems)
        {
            if (TryExtractFromProduce(ent, item, user))
                hasInserted = true;
        }

        return hasInserted;
    }
}
