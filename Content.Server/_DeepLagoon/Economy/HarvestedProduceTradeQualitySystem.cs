using System;
using System.Collections.Generic;
using Content.Server.Botany.Systems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Server._DeepLagoon.Economy;

/// <summary>One specific physical harvested food, not a gene or a forecast.
/// Store the original recipe and poorest observed physical condition so an eaten,
/// drained, or refilled crop cannot impersonate an untouched harvest.</summary>
[RegisterComponent]
public sealed partial class HarvestedProduceTradeQualityComponent : Component
{
    [DataField] public string SolutionName = string.Empty;
    [DataField] public Dictionary<string, int> OriginalCents = new();
    [DataField] public int LowestCondition = 100;
}

public sealed partial class HarvestedProduceTradeQualitySystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private FoodFreshnessSystem _freshness = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FoodComponent, ProduceGrownEvent>(OnGrown,
            after: [typeof(HarvestLimitSystem), typeof(RareHarvestSystem)]);
        SubscribeLocalEvent<HarvestedProduceTradeQualityComponent, SolutionContainerChangedEvent>(OnSolutionChanged);
    }

    private bool GenuineFood(EntityUid uid, ProduceComponent produce) =>
        !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) &&
        HasComp<ItemComponent>(uid) && HasComp<FoodComponent>(uid) &&
        !HasComp<MobStateComponent>(uid) && !HasComp<SeedComponent>(uid) && !HasComp<StackComponent>(uid) &&
        produce.PlantProtoId != null && produce.PlantData is { } snapshot &&
        !TerminatingOrDeleted(snapshot) && !EntityManager.IsQueuedForDeletion(snapshot) &&
        HasComp<PlantComponent>(snapshot) && Transform(snapshot).ParentUid == uid;

    private void OnGrown(Entity<FoodComponent> ent, ref ProduceGrownEvent args)
    {
        // This event follows the actual native/selector chemistry fill. A second
        // notification must never reset a partially consumed or contaminated item.
        if (HasComp<HarvestedProduceTradeQualityComponent>(ent.Owner) ||
            !TryComp<ProduceComponent>(ent.Owner, out var produce) || !GenuineFood(ent.Owner, produce) ||
            ent.Comp.Solution != produce.TargetSolution ||
            !_solutions.TryGetSolution(ent.Owner, ent.Comp.Solution, out _, out var solution))
            return;

        var original = new Dictionary<string, int>(StringComparer.Ordinal);
        // Positive quantities in a valid Solution sum to at most FixedPoint2.MaxValue.
        foreach (var (id, amount) in solution.Contents)
        {
            if (amount.Value > 0)
                original[id.Prototype.Id] = original.GetValueOrDefault(id.Prototype.Id) + amount.Value;
        }

        if (original.Count == 0)
            return;

        var quality = AddComp<HarvestedProduceTradeQualityComponent>(ent.Owner);
        quality.SolutionName = ent.Comp.Solution;
        quality.OriginalCents = original;
    }

    private void OnSolutionChanged(Entity<HarvestedProduceTradeQualityComponent> ent, ref SolutionContainerChangedEvent args)
    {
        // The serialized component and contained solution can start in either
        // order. Wait until map initialization is complete before reading a
        // loaded solution; market previews also settle the final actual state.
        if (args.SolutionId != ent.Comp.SolutionName ||
            MetaData(ent.Owner).EntityLifeStage < EntityLifeStage.MapInitialized)
            return;
        Observe(ent.Comp, args.Solution);
    }

    private static void Observe(HarvestedProduceTradeQualityComponent quality, Solution actual)
    {
        long initial = 0;
        long remaining = 0;
        foreach (var (id, amount) in quality.OriginalCents)
        {
            if (amount <= 0)
                continue;
            initial += amount;
            // Each original reagent is individually capped at its starting
            // quantity: unrelated additions do not offset missing ingredients.
            remaining += Math.Clamp(actual.GetTotalPrototypeQuantity(id).Value, 0, amount);
        }

        if (initial > 0)
            quality.LowestCondition = Math.Min(quality.LowestCondition, (int) (remaining * 100 / initial));
    }

    /// <summary>False for stock food and legacy produce without a proved original recipe.
    /// Such items use the existing stock-relative market condition rule.</summary>
    public bool TryGetCondition(EntityUid uid, out int condition)
    {
        condition = 0;
        if (!TryComp<HarvestedProduceTradeQualityComponent>(uid, out var quality) ||
            !TryComp<ProduceComponent>(uid, out var produce) ||
            !GenuineFood(uid, produce) || quality.OriginalCents.Count == 0 ||
            !TryComp<FoodComponent>(uid, out var food) || food.Solution != quality.SolutionName)
            return false;

        if (!_freshness.CanUseIngredient(uid) ||
            !_solutions.TryGetSolution(uid, food.Solution, out _, out var solution))
        {
            quality.LowestCondition = 0;
            return true;
        }

        Observe(quality, solution);
        condition = Math.Clamp(quality.LowestCondition, 0, 100);
        return true;
    }
}
