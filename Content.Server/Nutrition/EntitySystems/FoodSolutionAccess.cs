using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.FixedPoint;

namespace Content.Server.Nutrition.EntitySystems;

/// <summary>Empty space a player can actually fill in the edible (not hidden) solution.</summary>
internal static class FoodSolutionAccess
{
    internal static FixedPoint2? Remaining(IEntityManager entities, EntityUid item, string edible, Solution food)
    {
        if ((entities.TryGetComponent<InjectableSolutionComponent>(item, out var injectable) && injectable.Solution == edible) ||
            (entities.TryGetComponent<RefillableSolutionComponent>(item, out var refillable) && refillable.Solution == edible &&
             (refillable.MaxRefill is not { } limit || limit > 0)))
            return FixedPoint2.Max(FixedPoint2.Zero, food.AvailableVolume);
        return null;
    }
}
