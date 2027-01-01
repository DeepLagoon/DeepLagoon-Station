using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

/// <summary>Read-only seed count from correct round and species, only on learned produce genetics.</summary>
public sealed partial class PlantSelectorSeedExtractionSystem : EntitySystem
{
    [Dependency] private PlantSelectorMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorStateComponent, PlantSeedExtractionQueryEvent>(OnSeedExtraction);
    }

    private void OnSeedExtraction(Entity<PlantSelectorStateComponent> ent, ref PlantSeedExtractionQueryEvent args)
    {
        var state=ent.Comp;
        if (!HasComp<PlantComponent>(ent.Owner) || state.OwnedNodes.Count <= 1 ||
            state.SpeciesId != args.Prototype.Id ||
            MetaData(ent.Owner).EntityPrototype is { } actual && actual.ID != args.Prototype.Id ||
            !_map.TryGetMap(args.Prototype.Id, out var map))
            return;

        if (!SelectorSeedExtractionRules.TryEvaluate(map,state.RoundSeed,state.SpeciesId,state.OwnedNodes,
                args.NativeCount,false,out var result) || !result.Applied)
            return;

        args.Count=result.Count;
        args.PreventExtraction=result.PreventExtraction;
    }
}
