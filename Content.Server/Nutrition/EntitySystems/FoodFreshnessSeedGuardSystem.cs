using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Content.Server.Nutrition.EntitySystems;

/// <summary>Bridges shared seed extraction and composting to the server's live freshness timer.</summary>
public sealed partial class FoodFreshnessSeedGuardSystem : EntitySystem
{
    [Dependency] private FoodFreshnessSystem _freshness=default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ProduceComponent,FoodFreshnessUseAttemptEvent>(OnCheck);
    }

    private void OnCheck(Entity<ProduceComponent> ent,ref FoodFreshnessUseAttemptEvent args)
    {
        if(!args.Cancelled&&!_freshness.CanUseIngredient(ent.Owner))
            args.Cancelled=true;
    }
}
