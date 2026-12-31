using Content.Shared.Botany.Components;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.Shared.Botany.Systems;

/// <summary>Private physical solutions accessible only to the selector's trusted payment system.
/// Generic transfers, dispensers and solution enumeration may not drain escrow or stock.</summary>
public sealed partial class PlantSelectorSolutionGuardSystem : EntitySystem
{
    public const string Stock = "selectorStock";
    public const string Escrow = "selectorEscrow";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorModuleComponent, SolutionAccessAttemptEvent>(OnAccess);
    }

    private void OnAccess(Entity<PlantSelectorModuleComponent> ent, ref SolutionAccessAttemptEvent args)
    {
        if (args.SolutionName == Stock || args.SolutionName == Escrow)
            args.Cancelled = true;
    }
}
