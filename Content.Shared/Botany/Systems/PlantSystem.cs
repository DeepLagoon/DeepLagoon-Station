using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Examine;
using JetBrains.Annotations;
using Robust.Shared.Timing;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Systems;

/// <summary>
/// Handles plant behavior and growth processing.
/// </summary>
public sealed partial class PlantSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        _holderQuery = GetEntityQuery<PlantHolderComponent>();
        _trayQuery = GetEntityQuery<PlantTrayComponent>();
        _toxinsQuery = GetEntityQuery<PlantToxinsComponent>();
        _weedPestQuery = GetEntityQuery<PlantWeedPestComponent>();
        SubscribeLocalEvent<PlantComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PlantComponent, PlantAnalyzerAttemptEvent>(OnPlantAnalyzerAttempt);
        SubscribeLocalEvent<PlantComponent, PlantCrossPollinateEvent>(OnCrossPollinate);
        SubscribeLocalEvent<PlantComponent, PlantGrowEvent>(OnPlantGrow);
        SubscribeLocalEvent<PlantComponent, ExaminedEvent>(OnExamined);
    }

    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private PlantMutationSystem _mutation = default!;
    [Dependency] private PlantChemicalsSystem _speciesChemistry = default!;
    [Dependency] private PlantHolderSystem _plantHolder = default!;

     private EntityQuery<PlantHolderComponent> _holderQuery;
     private EntityQuery<PlantTrayComponent> _trayQuery;
     private EntityQuery<PlantToxinsComponent> _toxinsQuery;
     private EntityQuery<PlantWeedPestComponent> _weedPestQuery;

    private readonly List<Entity<PlantHolderComponent>> _holdersToUpdate = [];

    /// <summary>Server diagnostics use elapsed wall time for the complete scheduled growth pass.</summary>
    public event Action<TimeSpan>? UpdateMeasured;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var start = UpdateMeasured != null ? _gameTiming.RealTime : default;
        _holdersToUpdate.Clear();
        var query = EntityQueryEnumerator<PlantHolderComponent>();
        while (query.MoveNext(out var uid, out var plantHolder))
        {
            if (plantHolder.NextUpdate > _gameTiming.CurTime)
                continue;

            plantHolder.NextUpdate = _gameTiming.CurTime + plantHolder.CycleDelay;
            Dirty(uid, plantHolder);
            _holdersToUpdate.Add((uid, plantHolder));
        }

        foreach (var ent in _holdersToUpdate)
        {
            UpdatePlant(ent.AsNullable());
        }

        UpdateMeasured?.Invoke(_gameTiming.RealTime - start);
    }

    private void OnMapInit(Entity<PlantComponent> ent, ref MapInitEvent args)
    {
        PlantingPlant(ent.AsNullable(), initializeVariant: false);
    }

    private void OnPlantAnalyzerAttempt(Entity<PlantComponent> ent, ref PlantAnalyzerAttemptEvent args)
    {
        if (args.Handled)
            return;

        args.PlantData = ent.Owner;
        args.PlantProtoId = MetaData(ent.Owner).EntityPrototype?.ID;
        args.Handled = true;
    }

    private void OnCrossPollinate(Entity<PlantComponent> ent, ref PlantCrossPollinateEvent args)
    {
        if (!_botany.TryGetPlantComponent<PlantComponent>(args.PollenData, args.PollenProtoId, out var pollenData))
            return;

        _mutation.CrossInt(ref ent.Comp.Yield, pollenData.Yield);
        _mutation.CrossFloat(ref ent.Comp.Endurance, pollenData.Endurance);
        _mutation.CrossFloat(ref ent.Comp.Lifespan, pollenData.Lifespan);
        _mutation.CrossFloat(ref ent.Comp.Maturation, pollenData.Maturation);
        _mutation.CrossFloat(ref ent.Comp.Production, pollenData.Production);
        _mutation.CrossFloat(ref ent.Comp.Potency, pollenData.Potency);
        _mutation.CrossTrait(ent.Owner, args.PollenData);
        Dirty(ent);
    }

    private void OnPlantGrow(Entity<PlantComponent> ent, ref PlantGrowEvent args)
    {
        if (!_holderQuery.TryComp(ent.Owner, out var holder))
            return;

        // Check if plant is too old.
        var effective = args.Operational ?? GetOperationalStats(ent.AsNullable(), publishGrowth: true);
        if (_plantHolder.GetWearAge((ent.Owner, holder)) > (effective.Lifespan ?? ent.Comp.Lifespan))
            _plantHolder.AdjustsHealth(ent.Owner, -ent.Comp.OldAgeDamage);
    }

    private void OnExamined(Entity<PlantComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        using (args.PushGroup(nameof(PlantComponent)))
        {
            args.PushMarkup(GetPlantExamineMarkup(ent.AsNullable()));
            foreach (var mutation in GetPlantMutationDescriptions(ent.Owner))
            {
                args.PushMarkup(Loc.GetString(mutation));
            }
        }
    }

    /// <summary>
    /// Processes one plant's growth cycle and related effects.
    /// </summary>
    public void UpdatePlant(Entity<PlantHolderComponent?> ent, bool force = false)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        // A staged or superseded plant may still be a tray child during a synchronous
        // paid replacement. Only its actual occupant may process a growth/harvest tick.
        if (EntityManager.IsQueuedForDeletion(ent.Owner) ||
            TryGetTray(ent.Owner, out var currentTray) && currentTray.Comp.PlantEntity != ent.Owner)
            return;

        var curTime = _gameTiming.CurTime;

        if (!force && curTime < ent.Comp.LastCycle + ent.Comp.CycleDelay)
            return;

        ent.Comp.LastCycle = curTime;
        Dirty(ent, ent.Comp);

        if (_plantHolder.IsDead(ent.Owner))
            return;

        TryGetTray(ent.Owner, out var trayEnt);
        PlantOperationalStats? operational = TryComp<PlantComponent>(ent.Owner, out var genes)
            ? GetOperationalStats((ent.Owner, genes), publishGrowth: true) : null;
        var plantGrow = new PlantGrowEvent(trayEnt.Owner, operational is { AppliedSelectorState: true } ? operational : null,
            ScheduledCycle: !force);
        RaiseLocalEvent(ent.Owner, ref plantGrow);

        // Process mutations.
        foreach (var mutationTable in ent.Comp.MutationLevels.Keys)
        {
            var mutationBuildup = ent.Comp.MutationLevels[mutationTable];
            if (mutationBuildup <= 0)
                continue;

            ent.Comp.MutationLevels[mutationTable] = 0;
            Dirty(ent, ent.Comp);
            _mutation.CheckRandomMutations(ent.Owner, mutationTable, Math.Min(mutationBuildup, ent.Comp.MaxMutationLevel));
        }

        if (ent.Comp.Health <= 0)
            _plantHolder.KillPlant(ent.Owner);
    }

    /// <summary>
    /// Forces an update of the tray by external cause.
    /// </summary>
    [PublicAPI]
    public void ForceUpdate(Entity<PlantComponent?> ent)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        _plantHolder.AdjustsSkipAging(ent.Owner, 1);
        UpdatePlant(ent.Owner, force: true);
    }

    /// <summary>
    /// Tries to get the tray entity that the plant is in.
    /// </summary>
    [PublicAPI]
    public bool TryGetTray(Entity<PlantComponent?> ent, out Entity<PlantTrayComponent> trayEnt)
    {
        trayEnt = default!;
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return false;

        trayEnt.Owner = Transform(ent.Owner).ParentUid;
        if (!_trayQuery.TryComp(trayEnt.Owner, out var trayComp))
            return false;

        trayEnt.Comp = trayComp;
        return true;
    }

    /// <summary>
    /// Adjusts the potency of a plant component.
    /// </summary>
    [PublicAPI]
    public void AdjustPotency(Entity<PlantComponent?> ent, float amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.Potency = Math.Max(0, ent.Comp.Potency + amount);
        Dirty(ent);
    }

    /// <summary>
    /// Adjusts the lifespan of a plant component.
    /// </summary>
    [PublicAPI]
    public void AdjustLifespan(Entity<PlantComponent?> ent, int amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.Lifespan = Math.Max(0, ent.Comp.Lifespan + amount);
        Dirty(ent);
    }

    /// <summary>
    /// Adjusts the endurance of a plant component.
    /// </summary>
    [PublicAPI]
    public void AdjustEndurance(Entity<PlantComponent?> ent, int amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.Endurance = MathF.Max(0f, ent.Comp.Endurance + amount);
        Dirty(ent);
    }

    /// <summary>
    /// Adjusts the yield of a plant component.
    /// </summary>
    [PublicAPI]
    public void AdjustYield(Entity<PlantComponent?> ent, int amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.Yield = Math.Max(0, ent.Comp.Yield + amount);
        Dirty(ent);
    }

    /// <summary>
    /// Adjusts the maturation time of a plant component.
    /// Must be at least 1 to prevent divide-by-zero in growth stage calculations.
    /// </summary>
    [PublicAPI]
    public void AdjustMaturation(Entity<PlantComponent?> ent, float amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.Maturation = MathF.Max(1f, ent.Comp.Maturation + amount);
        Dirty(ent);

    }

    /// <summary>
    /// Adjusts the production time of a plant component.
    /// Must be at least 1.
    /// </summary>
    [PublicAPI]
    public void AdjustProduction(Entity<PlantComponent?> ent, float amount)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        ent.Comp.Production = MathF.Max(1f, ent.Comp.Production + amount);
        Dirty(ent);
    }

    /// <summary>
    /// Removes the plant from the tray.
    /// </summary>
    [PublicAPI]
    public void RemovePlant(Entity<PlantComponent?> ent)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        QueueDel(ent);
    }

    /// <summary>
    /// Gets the growth stage value of the plant.
    /// </summary>
    [PublicAPI]
    public int GetGrowthStageValue(Entity<PlantComponent?> ent, bool operational = false)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return 1;

        if (!_holderQuery.TryComp(ent.Owner, out var plantHolder))
            return 1;

        var stats = operational ? GetOperationalStats((ent.Owner, ent.Comp)) : PlantOperationalStats.Native(ent.Comp);
        return stats.GrowthStage(CompOrNull<PlantDormancyComponent>(ent.Owner)?.GrowthAge(plantHolder.Age) ?? plantHolder.Age, ent.Comp.GrowthStages);
    }

    /// <summary>
    /// Operational-only read. On the server, query the authoritative selector handler; on
    /// clients, consume the replicated final growth thresholds (never learned node IDs).
    /// The ordinary analyzer/transfer APIs continue to use PlantComponent and the default
    /// genetic growth helper. Snapshots can be queried with an explicit prototype, read-only.
    /// </summary>
    [PublicAPI]
    public PlantOperationalStats GetOperationalStats(Entity<PlantComponent?> ent, EntProtoId? prototype = null,
        bool publishGrowth = false)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return default;
        TryComp<PlantGrowthComponent>(ent.Owner, out var growth);
        TryComp<PlantToxinsComponent>(ent.Owner, out var toxins);
        TryComp<PlantHarvestComponent>(ent.Owner, out var harvest);
        TryComp<PlantAtmosphericComponent>(ent.Owner, out var atmosphere);
        var native = PlantOperationalStats.Native(ent.Comp, growth, toxins, harvest, atmosphere);
        if (_net.IsClient)
            return native.WithReplicatedGrowth(CompOrNull<PlantSelectorGrowthProjectionComponent>(ent.Owner));

        var stats = native;
        var actual = prototype;
        if (actual is null && MetaData(ent.Owner).EntityPrototype is { } source)
            actual = new EntProtoId(source.ID);
        if (actual is { } plantId)
        {
            var query = new PlantOperationalStatsQueryEvent(plantId, native);
            RaiseLocalEvent(ent.Owner, ref query);
            stats = query.Stats;
        }

        // Only a living/lifecycle entity gets transient replicated values. The produce chemistry
        // path never sets publishGrowth; copied genotype entities never receive projections.
        if (publishGrowth && _holderQuery.HasComp(ent.Owner) && MetaData(ent.Owner).EntityPrototype != null)
            PublishOperationalGrowth(ent.Owner, stats);
        return stats;
    }

    private void PublishOperationalGrowth(EntityUid uid, PlantOperationalStats stats)
    {
        if (!stats.AppliedSelectorState)
        {
            if (TryComp<PlantSelectorGrowthProjectionComponent>(uid, out var existing) && existing.Active)
            {
                existing.Active = false;
                Dirty(uid, existing);
            }
            return;
        }

        var projection = EnsureComp<PlantSelectorGrowthProjectionComponent>(uid);
        if (projection.Active && projection.Yield == stats.Yield &&
            projection.Maturation == stats.Maturation && projection.Production == stats.Production &&
            projection.Lifespan == stats.Lifespan && projection.HarvestMode == stats.HarvestMode &&
            projection.WaterConsumption == stats.WaterConsumption && projection.NutrientConsumption == stats.NutrientConsumption &&
            projection.ToxinsTolerance == stats.ToxinsTolerance && projection.RecoveryMultiplier == stats.RecoveryMultiplier &&
            projection.TemperatureRangeBonusK == stats.TemperatureRangeBonusK &&
            projection.SleepWithoutWater == stats.SleepWithoutWater)
            return;
        projection.Active = true;
        projection.Yield = stats.Yield;
        projection.Maturation = stats.Maturation;
        projection.Production = stats.Production;
        projection.Lifespan = stats.Lifespan;
        projection.HarvestMode = stats.HarvestMode;
        projection.WaterConsumption = stats.WaterConsumption;
        projection.NutrientConsumption = stats.NutrientConsumption;
        projection.ToxinsTolerance = stats.ToxinsTolerance;
        projection.RecoveryMultiplier = stats.RecoveryMultiplier;
        projection.TemperatureRangeBonusK = stats.TemperatureRangeBonusK;
        projection.SleepWithoutWater = stats.SleepWithoutWater;
        Dirty(uid, projection);
    }

    /// <summary>
    /// Gets the age at which the plant will next become ready for harvest.
    /// </summary>
    /// <returns>The plant age at the next harvest, or zero if the plant is unavailable.</returns>
    [PublicAPI]
    public int GetNextHarvestAge(Entity<PlantComponent?> ent, PlantOperationalStats? operational = null)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false)
            || !_holderQuery.TryComp(ent.Owner, out var holder))
            return 0;

        if (holder.ReadyForHarvest)
            return holder.Age;

        var stats = operational ?? PlantOperationalStats.Native(ent.Comp);
        var productionTicks = (int)MathF.Floor(stats.Production);
        var wakeAge = CompOrNull<PlantDormancyComponent>(ent.Owner)?.WakeAge ?? 0;
        var productionStartAge = holder.Age - wakeAge < stats.Maturation
            ? wakeAge + (int)MathF.Ceiling(stats.Maturation)
            : holder.LastHarvest + 1;

        return Math.Max(holder.Age, productionStartAge + productionTicks);
    }

    /// <summary>
    /// Planting a plant.
    /// </summary>
    [PublicAPI]
    public void PlantingPlant(Entity<PlantComponent?> ent, float? healthOverride = null, bool initializeVariant = true)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            return;

        if (!_holderQuery.TryComp(ent.Owner, out var plantHolder))
            return;

        if (initializeVariant && MetaData(ent.Owner).EntityPrototype is { } species)
            _speciesChemistry.EnsureSpeciesVariant(ent.Owner, new EntProtoId(species.ID));

        plantHolder.Health = healthOverride ?? ent.Comp.Endurance;
        Dirty(ent, plantHolder);
    }

    /// <summary>
    /// Gets the warnings markup of the plant.
    /// </summary>
    [PublicAPI]
    public string GetPlantWarningsMarkup(Entity<PlantHolderComponent?> ent) =>
        string.Join("\n", GetPlantWarnings(ent).Select(warning => warning.Localize()));

    public IEnumerable<AnalyzerWarning> GetPlantWarnings(Entity<PlantHolderComponent?> ent, bool includeReadings = false)
    {
        if (!Resolve(ent.Owner, ref ent.Comp, false))
            yield break;

        if (ent.Comp.ImproperHeat)
            yield return new("plant-component-improper-heat-warning",
                Violation: includeReadings ? ent.Comp.LastHeatViolation : null);

        if (ent.Comp.ImproperPressure)
            yield return new("plant-component-improper-pressure-warning",
                Violation: includeReadings ? ent.Comp.LastPressureViolation : null);

        if (ent.Comp.MissingGas)
            yield return new("plant-component-missing-gas-warning");

        if (!TryGetTray(ent.Owner, out var tray))
            yield break;

        if (_toxinsQuery.TryComp(ent.Owner, out var toxins) && GetOperationalStats(ent.Owner).IsToxinDamage(tray.Comp.ToxinLevel, toxins.ToxinsTolerance))
            yield return new("plant-component-toxins-high-warning");

        if (!_weedPestQuery.TryComp(ent.Owner, out var weedPest))
            yield break;

        if (tray.Comp.WeedLevel > weedPest.WeedTolerance)
            yield return new("plant-component-weeds-high-warning");

        if (tray.Comp.PestLevel > weedPest.PestTolerance)
            yield return new("plant-component-pests-high-warning");
    }

    /// <summary>
    /// Gets the non-mutation markup shown when examining a growing plant.
    /// </summary>
    [PublicAPI]
    public string GetPlantExamineMarkup(Entity<PlantComponent?> ent) =>
        string.Join("\n", GetPlantHealthWarnings(ent).Select(warning => warning.Localize()));

    public IEnumerable<AnalyzerWarning> GetPlantHealthWarnings(Entity<PlantComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !_holderQuery.TryComp(ent.Owner, out var holder))
            yield break;

        if (_plantHolder.IsDead(ent.Owner))
            yield return new("plant-component-dead-plant-matter-message");

        if (_plantHolder.GetHealthThreshold(ent.Owner))
        {
            yield return new("plant-component-something-already-growing-low-health-message",
                _plantHolder.GetWearAge((ent.Owner, holder)) > (GetOperationalStats(ent.Owner).Lifespan ?? ent.Comp.Lifespan)
                    ? "plant-component-plant-old-adjective"
                    : "plant-component-plant-unhealthy-adjective");
        }
    }

    /// <summary>
    /// Gets the mutation descriptions shown when examining a growing plant.
    /// </summary>
    [PublicAPI]
    public IEnumerable<LocId> GetPlantMutationDescriptions(EntityUid uid)
    {
        return AllComps<PlantTraitsComponent>(uid)
            .OrderBy(trait => trait.GetType().FullName)
            .Select(trait => trait.TraitState)
            .OfType<LocId>();
    }

    /// <summary>
    /// Gets the states markup of the plant.
    /// </summary>
    [PublicAPI]
    public string GetPlantStateMarkup(EntityUid uid, PlantComponent? component = null,
        PlantOperationalStats? operational = null)
    {
        if (component == null && !Resolve(uid, ref component, false))
            return string.Empty;

        var markup = new List<string>();
        markup.Add(Loc.GetString("seed-component-plant-yield-text", ("seedYield", operational?.Yield ?? component.Yield)));
        markup.Add(Loc.GetString("seed-component-plant-potency-text", ("seedPotency", operational?.Potency ?? component.Potency)));

        return string.Join("\n", markup);
    }
}
