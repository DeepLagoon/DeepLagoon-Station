using System;
using Content.Server.Nutrition.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.FixedPoint;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;

namespace Content.Server.Kitchen.EntitySystems;

public sealed partial class MicrowaveSystem
{
    private void CaptureCookIngredient(CookedPortionChemistry portion, EntityUid item, int units, bool debit)
    {
        if (units <= 0 || !TryComp<FoodComponent>(item, out var food) ||
            !_solutionContainer.TryGetSolution(item, food.Solution, out var source, out var actual))
            return;

        // Only the food's own edible solution, not its hidden compartments. Liquids
        // paid earlier, even when drained from this solid, are no longer in 'actual'.
        var consumed = units == 1 ? actual.Clone() : CookedPortionChemistry.ShareOf(actual, 0, units);
        // An internal/non-edible beaker compartment is not a second reservoir in the meal.
        var fillable = (TryComp<InjectableSolutionComponent>(item, out var injectable) && injectable.Solution == food.Solution) ||
                       (TryComp<RefillableSolutionComponent>(item, out var refillable) && refillable.Solution == food.Solution &&
                        (refillable.MaxRefill is not { } limit || limit > 0));
        var empty = fillable
            ? CookedPortionChemistry.Share(FixedPoint2.Max(actual.AvailableVolume, FixedPoint2.Zero), 0, units)
            : FixedPoint2.Zero;
        if (fillable)
            portion.RecordHeadroom(empty);
        Solution? reference = null;
        if (MetaData(item).EntityPrototype is {} proto &&
            proto.TryGetComponent<FoodComponent>(out var baseFood) &&
            proto.TryGetComponent<SolutionContainerManagerComponent>(out var baseContainer) &&
            baseContainer.Solutions?.TryGetValue(baseFood.Solution, out var standard) == true)
        {
            var templateUnits = proto.TryGetComponent<StackComponent>(out var stack) ? Math.Max(1, stack.Count) : 1;
            reference = templateUnits == 1 ? standard :
                CookedPortionChemistry.ShareOf(standard, (units - 1) % templateUnits, templateUnits);
        }

        // A non-stack is about to be deleted. In a reusable stack explicitly debit
        // the unit's chemistry so the next use cannot copy the original stack again.
        if (debit && (consumed.Volume > FixedPoint2.Zero || empty > FixedPoint2.Zero))
        {
            foreach (var (id, amount) in consumed.Contents)
                actual.RemoveReagent(id, amount);
            // The rest of a reusable stack keeps only the unused units' original room.
            if (fillable && units > 1)
                actual.MaxVolume = FixedPoint2.Max(actual.Volume, actual.MaxVolume - consumed.Volume - empty);
            _solutionContainer.UpdateChemicals(source.Value);
        }
        portion.Record(consumed, reference);
    }

    private void ApplyCookedChemistry(CookedPortionChemistry portion, EntityUid result, int index, int count)
    {
        if (!TryComp<FoodComponent>(result, out var food) ||
            !_solutionContainer.TryGetSolution(result, food.Solution, out var soln, out var target))
            return;

        var composed = portion.Compose(target, index, count);
        // A small prototype's capacity is not a reason to clip an improved harvest.
        // Publish the full solution once, not repeated transient mixtures/reactions.
        target.MaxVolume = portion.MaxVolumeFor(target.MaxVolume, composed.Volume, index, count);
        target.SetContents(composed.Contents);
        _solutionContainer.UpdateChemicals(soln.Value);
    }
}
