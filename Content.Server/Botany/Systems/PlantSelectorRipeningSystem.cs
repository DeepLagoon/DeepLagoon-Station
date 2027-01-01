using System;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.GameTicking;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager.Attributes;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

/// <summary>Living crop readiness history only. Not a gene or a snapshot-able plant trait.</summary>
[RegisterComponent]
public sealed partial class PlantSelectorRipeningComponent : Component
{
    [DataField("readyObserved")] public bool ReadyObserved { get; private set; }
    [DataField("completedCycles")] public int CompletedCycles { get; private set; }

    public void BeginReady()
    {
        ReadyObserved=true;
        CompletedCycles=0;
    }

    public void Reset()
    {
        ReadyObserved=false;
        CompletedCycles=0;
    }

    public void Observe(bool ready,bool scheduled)
    {
        if (!ready)
        {
            Reset();
            return;
        }
        if (!scheduled)
            return;
        if (!ReadyObserved)
        {
            // A legacy or replaced plant can be loaded in ready state without a known
            // onset. Its first observed scheduled cycle only starts tracking.
            BeginReady();
            return;
        }
        CompletedCycles=Math.Min(SelectorRipenessRules.RequiredCycles,
            Math.Clamp(CompletedCycles,0,SelectorRipenessRules.RequiredCycles)+1);
    }
}

/// <summary>Counts native scheduled growth cycles of a crop already marked ready, never wall time
/// or forced updates. Separate from genetics and existing completed harvest history.</summary>
public sealed partial class PlantSelectorRipeningSystem : EntitySystem
{
    [Dependency] private PlantSelectorMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();
        // Native HarvestSystem may automatically collect the crop in the same event.
        // Observe entry readiness before that system, so a ready crop sees this full scheduled cycle.
        SubscribeLocalEvent<PlantHolderComponent, PlantHarvestBeforeGrowthEvent>(OnGrowth);
        SubscribeLocalEvent<PlantHolderComponent, PlantHarvestReadiedEvent>(OnReadied);
        SubscribeLocalEvent<PlantHolderComponent, PlantHarvestedEvent>(OnHarvested);
        SubscribeLocalEvent<PlantHolderComponent, PlantDiedEvent>(OnDied);
        SubscribeLocalEvent<PlantSpeciesChangedEvent>(OnSpeciesChanged);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(args=>{
            var query=AllEntityQuery<PlantSelectorRipeningComponent>();
            while(query.MoveNext(out _,out var maturity))
                maturity.Reset();
        });
    }

    private void OnGrowth(Entity<PlantHolderComponent> ent,ref PlantHarvestBeforeGrowthEvent args)
    {
        if (ent.Comp.Dead || !ent.Comp.ReadyForHarvest || !HasComp<PlantHarvestComponent>(ent.Owner) ||
            !HasComp<PlantComponent>(ent.Owner) || MetaData(ent).EntityPrototype==null)
        {
            Reset(ent.Owner);
            return;
        }

        if (args.ScheduledCycle && !TerminatingOrDeleted(ent.Owner) && !EntityManager.IsQueuedForDeletion(ent.Owner))
            EnsureComp<PlantSelectorRipeningComponent>(ent.Owner).Observe(true,true);
    }

    private void OnReadied(Entity<PlantHolderComponent> ent,ref PlantHarvestReadiedEvent args)
    {
        if (ent.Comp.ReadyForHarvest && !ent.Comp.Dead && !TerminatingOrDeleted(ent.Owner) &&
            !EntityManager.IsQueuedForDeletion(ent.Owner) && MetaData(ent).EntityPrototype!=null)
            EnsureComp<PlantSelectorRipeningComponent>(ent.Owner).BeginReady();
    }

    // PlantHarvestedEvent is raised only when the entire batch has been issued, not on partial/retry.
    private void OnHarvested(Entity<PlantHolderComponent> ent,ref PlantHarvestedEvent args)=>Reset(ent.Owner);
    private void OnDied(Entity<PlantHolderComponent> ent,ref PlantDiedEvent args)=>Reset(ent.Owner);

    private void OnSpeciesChanged(ref PlantSpeciesChangedEvent args)
    {
        Reset(args.OldPlant);
        Reset(args.NewPlant);
    }

    private void Reset(EntityUid plant)
    {
        if (TryComp<PlantSelectorRipeningComponent>(plant,out var maturity))
            maturity.Reset();
    }

    public int GetNewBatchAmount(EntityUid plant,EntProtoId prototype,int actualAmount)
    {
        if (actualAmount<=0 || !TryComp<PlantHolderComponent>(plant,out var holder) ||
            holder.Dead || !holder.ReadyForHarvest || !HasComp<PlantHarvestComponent>(plant) ||
            TerminatingOrDeleted(plant) || EntityManager.IsQueuedForDeletion(plant) ||
            MetaData(plant).EntityPrototype?.ID!=prototype.Id ||
            !TryComp<PlantSelectorRipeningComponent>(plant,out var maturity) ||
            !maturity.ReadyObserved || maturity.CompletedCycles<SelectorRipenessRules.RequiredCycles ||
            !TryComp<PlantSelectorStateComponent>(plant,out var state) || state.OwnedNodes.Count<=1 ||
            state.SpeciesId!=prototype.Id || !_map.TryGetMap(prototype.Id,out var map) ||
            !SelectorRipenessRules.HasLearnedRipeness(map,state.RoundSeed,state.SpeciesId,state.OwnedNodes))
            return actualAmount;

        return SelectorRipenessRules.NewBatchAmount(actualAmount,maturity.CompletedCycles,true);
    }
}
