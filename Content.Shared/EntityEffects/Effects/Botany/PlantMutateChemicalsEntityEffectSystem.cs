using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Localizations;
using Content.Shared.Random;
using Robust.Shared.Prototypes;

namespace Content.Shared.EntityEffects.Effects.Botany;

/// <summary>
/// Entity effect that mutates the chemicals of a plant.
/// </summary>
/// <inheritdoc cref="EntityEffectSystem{T,TEffect}"/>
public sealed partial class PlantMutateChemicalsEntityEffectSystem : EntityEffectSystem<PlantComponent, PlantMutateChemicals>
{
    [Dependency] private PlantChemicalsSystem _plantChemicals = default!;
    [Dependency] private PlantHolderSystem _plantHolder = default!;

    protected override void Effect(Entity<PlantComponent> entity, ref EntityEffectEvent<PlantMutateChemicals> args)
    {
        switch (args.Effect.Mode)
        {
            case PlantChemistryMutationMode.AddWaste:
                _plantChemicals.AddWasteChemical(entity.Owner, args.Effect.RandomChemTables);
                break;
            case PlantChemistryMutationMode.AdjustExisting:
                _plantChemicals.AdjustExistingChemical(entity.Owner);
                break;
            case PlantChemistryMutationMode.FoodMin:
                if (!_plantHolder.IsDead(entity.Owner))
                    _plantChemicals.ImproveFoodMinimum(entity.Owner);
                break;
            default:
                _plantChemicals.MutateRandomChemical(entity.Owner, args.Effect.RandomChemTables);
                break;
        }
    }
}

/// <inheritdoc cref="EntityEffect"/>
public sealed partial class PlantMutateChemicals : EntityEffectBase<PlantMutateChemicals>
{
    /// <summary>
    /// Chemical tables from which this mutation can select.
    /// </summary>
    [DataField]
    public List<ProtoId<WeightedRandomFillSolutionPrototype>> RandomChemTables = [];

    [DataField]
    public PlantChemistryMutationMode Mode;

    /// <inheritdoc/>
    public override string EntityEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
    {
        if (Mode == PlantChemistryMutationMode.FoodMin)
            return Loc.GetString("entity-effect-guidebook-lagoon-food-min", ("chance", Probability));
        if (Mode == PlantChemistryMutationMode.AdjustExisting)
            return Loc.GetString("entity-effect-guidebook-lagoon-adjust-chemical");
        var list = new List<string>();

        // If your table doesn't exist, no guidebook for you!
        foreach (var tableId in RandomChemTables)
        {
            if (!prototype.Resolve(tableId, out var table))
                continue;

            foreach (var fill in table.Fills)
            {
                foreach (var reagent in fill.Reagents)
                {
                    if (!prototype.TryIndex<Content.Shared.Chemistry.Reagent.ReagentPrototype>(reagent, out var reagentPrototype))
                        continue;

                    list.Add(reagentPrototype.LocalizedName);
                }
            }
        }

        var names = ContentLocalizationManager.FormatListToOr(list);

        return Loc.GetString("entity-effect-guidebook-plant-mutate-chemicals", ("chance", Probability), ("name", names));
    }
}

public enum PlantChemistryMutationMode { Legacy, AddWaste, AdjustExisting, FoodMin }
