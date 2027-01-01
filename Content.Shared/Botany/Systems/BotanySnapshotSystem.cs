using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Traits.Components;

namespace Content.Shared.Botany.Systems;

/// <summary>Copies genetic components into owned snapshot entities using the official engine component-copy API.</summary>
public sealed partial class BotanySnapshotSystem : EntitySystem
{
    /// <summary>A complete live/harvest/selector genotype includes all of these
    /// standard BasePlant components. Analyzer-only edited packets contain only PlantComponent.</summary>
    public bool HasCompleteGenetics(EntityUid source) =>
        HasComp<PlantGrowthComponent>(source) && HasComp<PlantHarvestComponent>(source) &&
        HasComp<PlantChemicalsComponent>(source);

    public void CloneComponents(EntityUid source, EntityUid target, bool lifecycle, bool inheritSelectorState)
    {
        foreach (var component in AllComps(source))
        {
            var type = component.GetType();
            if (type.Namespace?.StartsWith("Content.Shared.Botany") != true
                || component is PlantDataComponent or PlantSelectorStateComponent or PlantSelectorGrowthProjectionComponent
                    or PlantSelectorAgingComponent or PlantDormancyComponent
                || !lifecycle && component is PlantHolderComponent)
                continue;
            CopyComp(source, target, component);
        }

        // A missing trait is a real absence in a complete genome. Copying just
        // present components would resurrect an innate trait removed by mutagen
        // when planting on top of a fresh prototype. Partial analyzer-only
        // snapshots still inherit the prototype's otherwise unmodified traits.
        if (HasCompleteGenetics(source))
        {
            foreach (var trait in AllComps(target).OfType<PlantTraitsComponent>().ToArray())
                if (!HasComp(source, trait.GetType()))
                    RemComp(target, trait.GetType());
        }

        // Selector progress is not part of ordinary genetic transfer. Inherit
        // only through explicit same-species reproduction; make an owned set.
        if (!inheritSelectorState)
            return;

        if (TryComp<PlantSelectorStateComponent>(source, out var state)
            && (MetaData(target).EntityPrototype is not { } targetSpecies || targetSpecies.ID == state.SpeciesId))
        {
            var copy = EnsureComp<PlantSelectorStateComponent>(target);
            copy.RoundSeed = state.RoundSeed;
            copy.SpeciesId = state.SpeciesId;
            copy.OwnedNodes = new HashSet<string>(state.OwnedNodes, StringComparer.Ordinal);
            copy.HarvestSingleOverride = state.HarvestSingleOverride;
            copy.HarvestModeOverride = state.HarvestModeOverride;
        }
        else if (HasComp<PlantSelectorStateComponent>(target))
        {
            RemComp<PlantSelectorStateComponent>(target);
        }
    }
}
