using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

/// <summary>Read-only selector stability check at the native existing chemical mutation seam.</summary>
public sealed partial class PlantSelectorChemicalStabilitySystem : EntitySystem
{
    [Dependency] private PlantSelectorMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorStateComponent, PlantExistingChemicalMutationAttemptEvent>(OnExistingMutation);
    }

    private void OnExistingMutation(Entity<PlantSelectorStateComponent> ent, ref PlantExistingChemicalMutationAttemptEvent args)
    {
        var state=ent.Comp;
        if (args.Cancelled || state.OwnedNodes.Count <= 1 ||
            !HasComp<PlantComponent>(ent.Owner) || state.SpeciesId != args.Prototype.Id ||
            MetaData(ent.Owner).EntityPrototype?.ID != args.Prototype.Id ||
            !_map.TryGetMap(args.Prototype.Id,out var map))
            return;

        if (SelectorChemicalStabilityRules.BlocksExistingQuantityChange(map,state.RoundSeed,state.SpeciesId,state.OwnedNodes))
            args.Cancelled=true;
    }
}
