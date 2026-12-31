using System.Diagnostics.CodeAnalysis;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Nutrition.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Server.Nutrition.EntitySystems;

/// <summary>
/// Keep mutations and other actual chemistry changes when an opted-in food is
/// transformed. Preserve the native recipe (e.g. coffee beans become coffee grounds)
/// rather than copying the entire source solution or adding the normal ingredients twice.
/// </summary>
public sealed partial class FoodProcessChemistrySystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    // Unlike ordinary slices, a bun is cut by SharpSystem into two *different*
    // prototypes. Their stock solutions must not overwrite the actual source.
    public void DivideFoodAcrossParts(EntityUid source, IReadOnlyList<EntityUid> parts)
    {
        if (parts.Count == 0 || !TryComp<FoodComponent>(source, out var food) ||
            !_solutions.TryGetSolution(source, food.Solution, out var sourceEntity, out var contents))
            return;

        var volume = contents.Volume;
        var capacity = contents.MaxVolume;
        for (var i = 0; i < parts.Count; ++i)
        {
            if (!TryComp<FoodComponent>(parts[i], out var part) ||
                !_solutions.TryGetSolution(parts[i], part.Solution, out var dstEntity, out var dst))
                continue;
            var paid = Content.Server.Kitchen.EntitySystems.CookedPortionChemistry.Share(volume, i, parts.Count);
            var inherited = Content.Server.Kitchen.EntitySystems.CookedPortionChemistry.Share(capacity, i, parts.Count);
            var portion = _solutions.SplitSolution(sourceEntity.Value, paid);
            _solutions.RemoveAllSolution(dstEntity.Value);
            dst.MaxVolume = FixedPoint2.Max(portion.Volume, FixedPoint2.Min(inherited, dst.MaxVolume));
            if (portion.Volume > FixedPoint2.Zero)
                _solutions.TryAddSolution(dstEntity.Value, portion);
            else
                _solutions.UpdateChemicals(dstEntity.Value);
        }
    }

    private bool TryReadIngredient(EntityUid source, [NotNullWhen(true)] out Solution? baseline,
        [NotNullWhen(true)] out Solution? actual, out FixedPoint2? headroom, bool useProcessingReference = false)
    {
        baseline = null;
        actual = null;
        headroom = null;
        if (TerminatingOrDeleted(source) || EntityManager.IsQueuedForDeletion(source) ||
            !TryComp<FoodComponent>(source, out var food) ||
            MetaData(source).EntityPrototype is not { } prototype ||
            !_solutions.TryGetSolution(source, food.Solution, out _, out actual))
            return false;

        // Special variants may use the same transformation as an ordinary source
        // but have their own stock chemistry. Only the ordinary recipe is already
        // represented by that result; preserve the variant's actual extra dose.
        // Explicit manual assembly continues to use its actual ingredient prototype.
        if (useProcessingReference && TryComp<FoodProcessChemistryComponent>(source, out var processing) &&
            processing.ReferencePrototype is { } reference)
        {
            if (!_prototypes.TryIndex(reference, out var ordinary))
                return false;
            prototype = ordinary;
        }

        if (!prototype.TryGetComponent<SolutionContainerManagerComponent>(out var baseContainer) ||
            baseContainer.Solutions is not { } baseSolutions ||
            !baseSolutions.TryGetValue(food.Solution, out baseline))
            return false;

        headroom = FoodSolutionAccess.Remaining(EntityManager, source, food.Solution, actual);
        return true;
    }

    public bool HasIngredientSolutions(EntityUid first, EntityUid second) =>
        TryReadIngredient(first, out _, out _, out _) && TryReadIngredient(second, out _, out _, out _);

    public bool CarryFoodDelta(EntityUid source, EntityUid result, bool thermal = false, EntityUid? ingredient = null)
    {
        // Cold one-to-one transforms remain opt-in; a paid manual assembly includes
        // both inputs. The prototype of the finished dish is still the stock recipe.
        if ((!thermal && ingredient == null && (!HasComp<FoodProcessChemistryComponent>(source) ||
                                                !HasComp<FoodProcessChemistryComponent>(result))) ||
            !TryComp<FoodComponent>(result, out var food) ||
            !_solutions.TryGetSolution(result, food.Solution, out var targetEntity, out var target))
            return false;

        var portion = new CookedPortionChemistry(thermal);
        bool Record(EntityUid item)
        {
            if (!TryReadIngredient(item, out var baseline, out var actual, out var room, useProcessingReference: ingredient == null))
                return false;

            portion.Record(actual, baseline);
            if (room is { } remaining)
                portion.RecordHeadroom(remaining);
            return true;
        }

        if (!Record(source) || ingredient is { } other && !Record(other))
            return false;

        var changed = portion.ApplyNetChanges(target);
        var maxVolume = portion.MaxVolumeFor(target.MaxVolume, target.Volume, 0, 1);
        if (changed || maxVolume != target.MaxVolume)
        {
            target.MaxVolume = maxVolume;
            _solutions.UpdateChemicals(targetEntity.Value);
        }
        return true;
    }
}
