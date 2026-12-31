using System.Linq;
using Content.Server.Construction;
using Content.Server.Nutrition.Components;
using Content.Shared.Construction.Prototypes;
using Content.Shared.Construction.Steps;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;

namespace Content.Server.Nutrition.EntitySystems;

/// <summary>Actual new food produced by existing hot plate/grill construction
/// after a temperature step. Never reset on arbitrary transforms
/// such as dough shaping, on temperature change alone, or simple movement.</summary>
public sealed partial class FoodHeatFreshnessSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private FoodFreshnessSystem _freshness = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FoodComponent, AfterConstructionChangeEntityEvent>(OnCookedEntity);
    }

    private void OnCookedEntity(Entity<FoodComponent> ent, ref AfterConstructionChangeEntityEvent args)
    {
        if (args.PreviousNode == null || !_prototypes.TryIndex<ConstructionGraphPrototype>(args.Graph, out var graph) ||
            !graph.Nodes.TryGetValue(args.PreviousNode, out var previous) || previous.GetEdge(args.CurrentNode) is not { } edge)
            return;

        if (edge.Steps.Any(step => step is TemperatureConstructionGraphStep temperature && temperature.MinTemperature.HasValue))
            _freshness.StartPreparedFood(ent.Owner);
    }
}
