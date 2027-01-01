using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.GameTicking;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

/// <summary>After the first real completed harvest of this crop, every later native
/// age advance earns half a tick of deferred biological wear while the node stays valid.
/// The native chronological counter is never changed by this system.</summary>
public sealed partial class PlantSelectorAgingSystem : EntitySystem
{
    [Dependency] private HarvestLimitSystem _harvests = default!;
    [Dependency] private PlantSelectorMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorStateComponent, PlantAgeAdjustedEvent>(OnAgeAdjusted);
        SubscribeLocalEvent<PlantSelectorAgingComponent, PlantWearAgeQueryEvent>(OnWearAge);
        SubscribeLocalEvent<PlantSelectorAgingComponent, PlantDiedEvent>(OnDied);
        SubscribeLocalEvent<PlantSpeciesChangedEvent>(OnSpeciesChanged);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private bool IsActive(EntityUid plant, PlantSelectorStateComponent state, PlantSelectorAgingComponent? aging)
    {
        // Count only completed batches belonging to the current living crop;
        // queued/dying crops, old pending batches and anonymous snapshots are excluded.
        if (_harvests.ReadCompletedHarvests(plant) is not { } count ||
            count <= (aging?.HarvestFloor ?? 0) || !HasComp<PlantComponent>(plant) ||
            !HasComp<PlantHarvestComponent>(plant) ||
            state.OwnedNodes is not { Count: > 1 } ||
            MetaData(plant).EntityPrototype?.ID != state.SpeciesId ||
            !_map.TryGetMap(state.SpeciesId, out var map))
            return false;

        return SelectorAgingRules.HasLearnedSlowAging(map, state.RoundSeed, state.SpeciesId, state.OwnedNodes);
    }

    private void OnAgeAdjusted(Entity<PlantSelectorStateComponent> ent, ref PlantAgeAdjustedEvent args)
    {
        TryComp<PlantSelectorAgingComponent>(ent.Owner, out var aging);
        if (args.CurrentAge < args.PreviousAge || !IsActive(ent.Owner, ent.Comp, aging))
        {
            if (aging != null)
                Reset(ent.Owner, aging);
            return;
        }
        if (args.CurrentAge == args.PreviousAge)
            return;

        aging ??= EnsureComp<PlantSelectorAgingComponent>(ent.Owner);
        if (aging.RoundSeed != ent.Comp.RoundSeed || aging.SpeciesId != ent.Comp.SpeciesId)
        {
            Reset(ent.Owner, aging);
            aging.RoundSeed = ent.Comp.RoundSeed;
            aging.SpeciesId = ent.Comp.SpeciesId;
        }
        var discount = SelectorAgingRules.EarnHalfTicks(aging.DeferredHalfTicks, args.PreviousAge, args.CurrentAge);
        if (discount == aging.DeferredHalfTicks)
            return;
        aging.DeferredHalfTicks = discount;
        Dirty(ent.Owner, aging);
    }

    private void OnWearAge(Entity<PlantSelectorAgingComponent> ent, ref PlantWearAgeQueryEvent args)
    {
        if (!TryComp<PlantSelectorStateComponent>(ent.Owner, out var state) ||
            ent.Comp.RoundSeed != state.RoundSeed || ent.Comp.SpeciesId != state.SpeciesId ||
            !IsActive(ent.Owner, state, ent.Comp))
        {
            Reset(ent.Owner, ent.Comp);
            return;
        }

        args.WearAge = SelectorAgingRules.WearAge(args.ChronologicalAge, ent.Comp.DeferredHalfTicks);
    }

    private void OnDied(Entity<PlantSelectorAgingComponent> ent, ref PlantDiedEvent args) => Reset(ent.Owner, ent.Comp);

    private void OnSpeciesChanged(ref PlantSpeciesChangedEvent args)
    {
        if (TryComp<PlantSelectorAgingComponent>(args.OldPlant, out var old))
            Reset(args.OldPlant, old);
        if (TryComp<PlantSelectorAgingComponent>(args.NewPlant, out var replacement))
        {
            Reset(args.NewPlant, replacement);
            replacement.HarvestFloor = 0;
        }
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        var clocks = AllEntityQuery<PlantSelectorAgingComponent>();
        while (clocks.MoveNext(out var plant, out var aging))
            Reset(plant, aging);

        // Usually the round cleanup deletes all plants. If a plant is exceptionally
        // retained, don't treat its old round harvest count as a new completed crop.
        var histories = AllEntityQuery<PlantHarvestHistoryComponent>();
        while (histories.MoveNext(out var plant, out var history))
        {
            if (history.KnownCompleted is not > 0 || TerminatingOrDeleted(plant) ||
                EntityManager.IsQueuedForDeletion(plant) || !HasComp<PlantHolderComponent>(plant))
                continue;
            EnsureComp<PlantSelectorAgingComponent>(plant).HarvestFloor = history.KnownCompleted.Value;
        }
    }

    private void Reset(EntityUid plant, PlantSelectorAgingComponent aging)
    {
        aging.RoundSeed = null;
        aging.SpeciesId = null;
        if (aging.DeferredHalfTicks == 0)
            return;
        aging.DeferredHalfTicks = 0;
        Dirty(plant, aging);
    }
}
