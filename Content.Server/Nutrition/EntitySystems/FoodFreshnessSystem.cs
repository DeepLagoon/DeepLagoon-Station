using System;
using System.Collections.Generic;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Server.Nutrition.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Examine;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Analyzers;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Serialization.Manager.Attributes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using Robust.Shared.Timing;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Nutrition.EntitySystems;

/// <summary>Actual freshness only; independent from corpse/meat Perishable and RotInto.</summary>
[RegisterComponent,AutoGenerateComponentPause]
public sealed partial class FoodFreshnessTimerComponent : Component
{
    [DataField] public bool FreshnessInitialized;
    [DataField] public TimeSpan Remaining;
    [DataField] public bool Cold;
    [DataField] public bool HarvestAdjusted;
    [DataField(customTypeSerializer:typeof(TimeOffsetSerializer)),AutoPausedField]
    public TimeSpan LastSample;
    public bool Expiring;

    public void Initialize(TimeSpan lifetime,TimeSpan now,bool cold)
    {
        if(FreshnessInitialized) return;
        Restart(lifetime,now,cold,false);
    }

    public void Restart(TimeSpan lifetime,TimeSpan now,bool cold,bool finalized)
    {
        FreshnessInitialized=true;
        Remaining=lifetime>TimeSpan.Zero?lifetime:TimeSpan.Zero;
        Cold=cold;
        LastSample=now;
        HarvestAdjusted=finalized;
    }

    /// <summary>Settle exact elapsed game time using previous verified storage state.
    /// Only a missed transition found by the sweep is charged conservatively.</summary>
    public void Observe(TimeSpan now,bool currentCold,bool conservative)
    {
        if(!FreshnessInitialized) return;
        if(now>LastSample && (!Cold || conservative && !currentCold))
        {
            var elapsed=(decimal)now.Ticks-LastSample.Ticks;
            var remaining=Math.Max(0m,(decimal)Remaining.Ticks-elapsed);
            Remaining=TimeSpan.FromTicks((long)remaining);
        }
        if(now>=LastSample)
            LastSample=now;
        Cold=currentCold;
    }

    /// <summary>Initial grown-product genetics may replace the base lifetime once,
    /// preserving any elapsed time, never re-freshening an already expired item.</summary>
    public bool ApplyHarvestLifetime(TimeSpan lifetime)
    {
        if(!FreshnessInitialized || HarvestAdjusted || Remaining<=TimeSpan.Zero || lifetime<=TimeSpan.Zero)
            return false;
        var consumed=Math.Max(0m,(decimal)SelectorFreshnessRules.RawDuration.Ticks-Remaining.Ticks);
        Remaining=TimeSpan.FromTicks((long)Math.Max(0m,(decimal)lifetime.Ticks-consumed));
        HarvestAdjusted=true;
        return true;
    }
}

/// <summary>Game-time freshness, actual cold storage pause, and one expired waste replacement.
/// External cooking/slicing hooks use the public guarded API only after actual successful work.</summary>
public sealed partial class FoodFreshnessSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing=default!;
    [Dependency] private AtmosphereSystem _atmosphere=default!;
    [Dependency] private MetaDataSystem _metaData=default!;
    [Dependency] private SharedContainerSystem _containers=default!;
    [Dependency] private TransformSystem _transform=default!;
    [Dependency] private PlantSelectorMapSystem _map=default!;
    [Dependency] private SharedSolutionContainerSystem _solutions=default!;
    [Dependency] private PlantTraySystem _trays=default!;
    [Dependency] private SharedPopupSystem _popup=default!;

    private TimeSpan _nextSweep;
    private static readonly TimeSpan SweepInterval=TimeSpan.FromSeconds(1);
    // Match native meat freezing temperature; vacuum is not a refrigerated room.
    private const float FreezingTemperature = Atmospherics.T0C + 0.85f;
    private const float MinimumColdRoomPressure = 5f;
    public const string ExpiredPrototype="FoodExpiredWaste";
    private readonly List<EntityUid> _expired=new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RawFreshProduceComponent,ComponentStartup>(OnRawStarted);
        SubscribeLocalEvent<RawFreshProduceComponent,ProduceGrownEvent>(OnGrown);
        SubscribeLocalEvent<FoodFreshnessTimerComponent,ComponentStartup>(OnTimerStarted);
        SubscribeLocalEvent<FoodFreshnessTimerComponent,ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<ExpiredFoodComponent,AfterInteractEvent>(OnCompostWaste);
        // Owner-side native events broadcast after the containment transaction succeeded.
        SubscribeLocalEvent<EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<EntRemovedFromContainerMessage>(OnRemoved);
    }

    private bool Live(EntityUid uid)=>uid.Valid&&!TerminatingOrDeleted(uid)&&!EntityManager.IsQueuedForDeletion(uid);
    private bool EligibleFood(EntityUid uid)=>Live(uid)&&HasComp<ItemComponent>(uid)&&HasComp<FoodComponent>(uid)&&
        !HasComp<MobStateComponent>(uid)&&!HasComp<SeedComponent>(uid)&&!HasComp<StackComponent>(uid)&&
        !HasComp<PerishableComponent>(uid)&&!HasComp<RotIntoComponent>(uid)&&!HasComp<ExpiredFoodComponent>(uid);
    private bool IsRaw(EntityUid uid)=>TryComp<RawFreshProduceComponent>(uid,out var marker)&&
        SelectorFreshnessRules.IsEnabled(marker)&&EligibleFood(uid)&&
        TryComp<ProduceComponent>(uid,out var produce)&&produce.PlantProtoId!=null;

    private bool IsColdContainer(BaseContainer container)=>TryComp<FoodColdStorageComponent>(container.Owner,out var marker)&&
        marker.ContainerId==container.ID;

    private bool IsInColdStorage(EntityUid uid, TransformComponent? transform = null)
    {
        // Native insert sets InContainer before parenting and raises the owner event
        // only after InternalInsert; remove clears it before its post-remove event.
        if(!TryComp(uid,out MetaDataComponent? metadata) ||
            (metadata.Flags&MetaDataFlags.InContainer)==0 ||
            (transform == null && !TryComp(uid,out transform)))
            return false;
        foreach(var container in _containers.GetContainingContainers((uid,transform!)))
            if(IsColdContainer(container))
                return true;
        return false;
    }

    private bool IsCold(EntityUid uid)
    {
        if (!TryComp(uid, out TransformComponent? transform))
            return false;
        if (IsInColdStorage(uid, transform))
            return true;
        if (transform.GridUid is not { } grid || !_atmosphere.HasAtmosphere(grid))
            return false;

        // A real freezer room is cold gas on the grid, not the 2.7K vacuum
        // fallback. This read happens only during existing freshness sampling;
        // it never excites atmosphere or adds another per-frame entity query.
        return _atmosphere.GetTileMixture((uid, transform), excite: false) is
            { Temperature: < FreezingTemperature, Pressure: > MinimumColdRoomPressure };
    }

    private FoodFreshnessTimerComponent InitializeRaw(EntityUid uid)
    {
        var timer=EnsureComp<FoodFreshnessTimerComponent>(uid);
        if (!timer.FreshnessInitialized)
            timer.Initialize(SelectorFreshnessRules.RawDuration,SampleTime(uid),IsCold(uid));
        return timer;
    }

    private void OnRawStarted(Entity<RawFreshProduceComponent> ent,ref ComponentStartup args)
    {
        if(IsRaw(ent.Owner)) InitializeRaw(ent.Owner);
    }

    private void OnTimerStarted(Entity<FoodFreshnessTimerComponent> ent,ref ComponentStartup args)
    {
        if(ent.Comp.FreshnessInitialized) Refresh(ent.Owner,ent.Comp,false);
    }

    private void OnGrown(Entity<RawFreshProduceComponent> ent,ref ProduceGrownEvent args)
    {
        if(!IsRaw(ent.Owner)||!TryComp<ProduceComponent>(ent.Owner,out var produce))
            return;
        var timer=InitializeRaw(ent.Owner);
        Refresh(ent.Owner,timer,false);
        var lifetime=SelectorFreshnessRules.RawDuration;
        if(produce.PlantData is { } genetics && produce.PlantProtoId is { } prototype &&
            TryComp<PlantSelectorStateComponent>(genetics,out var state) &&
            state.SpeciesId==prototype.Id && _map.TryGetMap(prototype.Id,out var map) &&
            SelectorFreshnessRules.TryEvaluate(map,state.RoundSeed,state.SpeciesId,state.OwnedNodes,
                SelectorFreshnessRules.RawMinutes,out var minutes) &&
            SelectorFreshnessRules.TryDuration(minutes,out var resolved))
            lifetime=resolved;
        timer.ApplyHarvestLifetime(lifetime);
    }

    private void OnInserted(EntInsertedIntoContainerMessage args)=>OnStorageChanged(args.Entity,args.Container);
    private void OnRemoved(EntRemovedFromContainerMessage args)=>OnStorageChanged(args.Entity,args.Container);

    private void OnStorageChanged(EntityUid changed,BaseContainer container)
    {
        // Most global inventory events are unrelated to cold storage and cheap to ignore.
        // Ambient room transitions are sampled by the ordinary one-second sweep.
        // Do not traverse unrelated inventory hierarchies simply because they are
        // currently on a refrigerated tile.
        if(!IsColdContainer(container)&&!IsInColdStorage(container.Owner)) return;
        var stack=new Stack<EntityUid>();var seen=new HashSet<EntityUid>();
        stack.Push(changed);
        while(stack.Count>0)
        {
            var uid=stack.Pop();
            if(!seen.Add(uid)||!Live(uid)) continue;
            if(TryComp<FoodFreshnessTimerComponent>(uid,out var timer))
                Refresh(uid,timer,false);
            if(!TryComp<ContainerManagerComponent>(uid,out var manager)) continue;
            foreach(var childContainer in _containers.GetAllContainers(uid,manager))
                foreach(var child in childContainer.ContainedEntities)
                    stack.Push(child);
        }
        // Never spawn/delete inside native insert/remove messages (the container is still
        // verifying postconditions). Expiry conversion is done separately by the sweep.
    }

    // If containment changes on a parked/paused map, settle only until its actual
    // pause instant, then change cold state. Native AutoPausedField shifts this
    // timestamp on unpause, so neither the paused interval nor pre-pause warm time is lost.
    private TimeSpan SampleTime(EntityUid uid)=>_timing.CurTime-_metaData.GetPauseTime(uid);

    private void Refresh(EntityUid uid,FoodFreshnessTimerComponent timer,bool conservative)
    {
        if(!Live(uid)) return;
        timer.Observe(SampleTime(uid),IsCold(uid),conservative);
    }

    public bool TryReadRemaining(EntityUid uid,out TimeSpan remaining)
    {
        remaining=TimeSpan.Zero;
        if(!Live(uid)||HasComp<ExpiredFoodComponent>(uid)) return false;
        if(!TryComp<FoodFreshnessTimerComponent>(uid,out var timer))
        {
            if(!IsRaw(uid)) return false;
            timer=InitializeRaw(uid);
        }
        Refresh(uid,timer,true);
        remaining=timer.Remaining;
        return true;
    }

    /// <summary>Preflight for recipe/assembly/slicing and their actual commit.
    /// Untracked native foods keep their established behaviors.</summary>
    public bool CanUseIngredient(EntityUid uid)=>Live(uid)&&!HasComp<ExpiredFoodComponent>(uid)&&
        (!TryReadRemaining(uid,out var remaining)||remaining>TimeSpan.Zero);

    /// <summary>Start the ordinary raw lifetime on a newly created food byproduct
    /// of an already validated harvest. Unlike a ProduceComponent this carries
    /// no plant data or seeds. Repeated notifications never restart the timer.</summary>
    public bool StartRawHarvestFood(EntityUid result)
    {
        if(!EligibleFood(result)) return false;
        return InitializeRaw(result).Remaining>TimeSpan.Zero;
    }

    /// <summary>Only invoke after a real, validated successful preparation/assembly.</summary>
    public bool StartPreparedFood(EntityUid result)
    {
        if(!EligibleFood(result)||!CanUseIngredient(result)) return false;
        EnsureComp<FoodFreshnessTimerComponent>(result).Restart(SelectorFreshnessRules.PreparedDuration,
            SampleTime(result),IsCold(result),true);
        return true;
    }

    /// <summary>Only invoke during actual slicing after the source passes preflight.
    /// A nearly expired source never becomes a fresh 45-minute slice.</summary>
    public bool StartSlicedFood(EntityUid source,EntityUid slice)
    {
        if(!EligibleFood(slice)||!CanUseIngredient(source)||HasComp<PerishableComponent>(source)||HasComp<RotIntoComponent>(source))
            return false;
        var remaining=TryReadRemaining(source,out var sourceRemaining)?sourceRemaining:SelectorFreshnessRules.CutDuration;
        var cut=SelectorFreshnessRules.SlicedDuration(remaining);
        if(cut<=TimeSpan.Zero) return false;
        EnsureComp<FoodFreshnessTimerComponent>(slice).Restart(cut,SampleTime(slice),IsCold(slice),true);
        return true;
    }

    /// <summary>Non-cooking transformations such as rolling dough do not refresh its age.
    /// Return false for untracked food; the caller must separately preflight CanUseIngredient.
    /// Only call for a newly created real replacement.</summary>
    public bool CarryFreshness(EntityUid source,EntityUid result)
    {
        if(!EligibleFood(result)||!CanUseIngredient(source)||!TryReadRemaining(source,out var remaining)||remaining<=TimeSpan.Zero)
            return false;
        EnsureComp<FoodFreshnessTimerComponent>(result).Restart(remaining,SampleTime(result),IsCold(result),true);
        return true;
    }
    private void OnExamined(Entity<FoodFreshnessTimerComponent> ent,ref ExaminedEvent args)
    {
        if(!args.IsInDetailsRange||!TryReadRemaining(ent.Owner,out var remaining)) return;
        if(remaining<=TimeSpan.Zero)
            args.PushMarkup(Loc.GetString("food-freshness-expired"));
        else
            args.PushMarkup(Loc.GetString(ent.Comp.Cold?"food-freshness-cold":"food-freshness-remaining",
                ("minutes",(long)Math.Ceiling(remaining.TotalMinutes))));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now=_timing.CurTime;
        if(now<_nextSweep) return;
        _nextSweep=now+SweepInterval;
        _expired.Clear();
        var query=EntityQueryEnumerator<FoodFreshnessTimerComponent>();
        while(query.MoveNext(out var uid,out var timer))
        {
            if(!Live(uid)||timer.Expiring||!EligibleFood(uid)) continue;
            Refresh(uid,timer,true);
            if(timer.FreshnessInitialized&&timer.Remaining<=TimeSpan.Zero)
                _expired.Add(uid);
        }
        foreach(var uid in _expired)
            TryExpire(uid);
    }

    private float CompostNutrition(EntityUid source)
    {
        if (!TryComp<FoodComponent>(source, out var food) ||
            !_solutions.TryGetSolution(source, food.Solution, out _, out var solution))
            return 0f;

        // A small fraction of still-present ordinary nutrients, never the fruit's
        // potency, dangerous chemicals or seed data. No bonus for an empty item.
        var nutrients = 0f;
        foreach (var (id, amount) in solution.Contents)
        {
            if (id.Prototype.Id is "Nutriment" or "Vitamin" or "Protein")
                nutrients += amount.Float();
        }
        return Math.Clamp(nutrients * 0.1f, 0f, 2f);
    }

    private void OnCompostWaste(Entity<ExpiredFoodComponent> waste, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target ||
            !Live(waste.Owner) || !TryComp<PlantTrayComponent>(target, out var tray))
            return;

        args.Handled = true;
        if (waste.Comp.CompostNutrition <= 0f)
        {
            _popup.PopupCursor(Loc.GetString("food-compost-no-nutrients"), args.User);
            return;
        }

        if (tray.NutritionLevel >= tray.MaxNutritionLevel)
        {
            _popup.PopupCursor(Loc.GetString("food-compost-tray-full"), args.User);
            return;
        }

        // Spend exactly once, even across interactions before the delete queue flushes.
        QueueDel(waste.Owner);
        _trays.AdjustNutrient((target, tray), waste.Comp.CompostNutrition);
        _popup.PopupCursor(Loc.GetString("plant-produce-component-compost-popup",
            ("owner", target), ("usingItem", waste.Owner)), args.User);
    }

    private void TryExpire(EntityUid uid)
    {
        if(!EligibleFood(uid)||IsPaused(uid)||!TryComp<FoodFreshnessTimerComponent>(uid,out var timer)||
            !timer.FreshnessInitialized||timer.Remaining>TimeSpan.Zero||timer.Expiring)
            return;
        timer.Expiring=true;
        EntityUid expired=EntityUid.Invalid;
        try
        {
            expired=Spawn(ExpiredPrototype,_transform.GetMapCoordinates(uid));
            if(!Live(uid)||!TryComp<FoodFreshnessTimerComponent>(uid,out var still)||!ReferenceEquals(still,timer)||
                still.Remaining>TimeSpan.Zero)
            {
                QueueDel(expired);
                return;
            }
            // Commit only a small, non-edible compost credit, not a reagent solution.
            if (TryComp<ExpiredFoodComponent>(expired, out var waste))
                waste.CompostNutrition = CompostNutrition(uid);
            // Commit old item deletion before attempting optional placement; the waste
            // has no edible solution/genetics and cannot enter recipes or extraction.
            QueueDel(uid);
            _transform.DropNextTo(expired,uid);
        }
        catch(Exception ex)
        {
            if(Live(uid)&&expired.Valid&&Live(expired)) QueueDel(expired);
            Log.Error($"Food freshness conversion failed for {uid}: {ex}");
        }
        finally
        {
            timer.Expiring=false;
        }
    }
}
