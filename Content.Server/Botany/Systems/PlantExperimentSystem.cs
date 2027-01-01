using System.Linq;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._ES.TileFires;
using Content.Shared.GameTicking;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Botany.Systems;

/// <summary>Environmental routes use actual living tray occupants and ordinary
/// species mutation; progress never lives in transferable genetics.</summary>
public sealed partial class PlantExperimentSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private AtmosphereSystem _atmosphere = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private PlantMutationSystem _mutation = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantHolderSystem _health = default!;

    private const int HyperzineCycles = 12;
    private const int PestCycles = 20;
    private readonly Dictionary<EntityUid, Dictionary<string, PlantExperimentProgress>> _progress = new();
    private readonly Dictionary<EntityUid, PlantExperimentRulePrototype> _pending = new();
    private readonly Dictionary<EntityUid, PlantExperimentRulePrototype> _pausedPending = new();
    private Dictionary<string, PlantExperimentRulePrototype[]>? _rulesBySpecies;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantTrayComponent, TrayUpdateEvent>(OnTray);
        SubscribeLocalEvent<PlantDataComponent, PlantGrowEvent>(OnGrow,
            before: [typeof(PlantToxinsSystem), typeof(PlantWeedPestSystem), typeof(PlantGrowthSystem)]);
        SubscribeLocalEvent<PlantDataComponent, PlantReagentMetabolizedEvent>(OnReagent);
        SubscribeLocalEvent<PlantDataComponent, PlantExperimentReadingsQueryEvent>(OnReadings);
        SubscribeLocalEvent<PlantDataComponent, PlantCrossPollinateEvent>(OnCross);
        SubscribeLocalEvent<PlantDataComponent, PlantPestExperimentDamageEvent>(OnPestDamage);
        SubscribeLocalEvent<PlantDataComponent, PlantDiedEvent>(OnDeath);
        SubscribeLocalEvent<PlantDataComponent, EntityTerminatingEvent>(OnTerminating);
        SubscribeLocalEvent<PlantDataComponent, EntityPausedEvent>(OnPaused);
        SubscribeLocalEvent<PlantDataComponent, EntityUnpausedEvent>(OnUnpaused);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(args =>
        {
            if (!args.TryGetModified<PlantExperimentRulePrototype>(out var changed))
                return;

            _rulesBySpecies = null;
            // Old exposure/queued rules need not satisfy replacement thresholds
            // or species. Preserve progress only for the unaffected rules.
            foreach (var (plant, states) in _progress)
            {
                foreach (var id in changed)
                    states.Remove(id);
                if (states.Count == 0)
                    _progress.Remove(plant);
            }
            foreach (var (plant, rule) in _pending.Where(pair => changed.Contains(pair.Value.ID)).ToArray())
                _pending.Remove(plant);
            foreach (var (plant, rule) in _pausedPending.Where(pair => changed.Contains(pair.Value.ID)).ToArray())
                _pausedPending.Remove(plant);
        });
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => ClearProgress());
    }

    // Tray observation and every metabolized reagent query the same species.
    // Preserve prototype order within a species, but don't enumerate *all* rules
    // or allocate a LINQ closure for every plant event (including irrelevant crops).
    private PlantExperimentRulePrototype[] Rules(EntityUid plant)
    {
        var species = MetaData(plant).EntityPrototype?.ID;
        _rulesBySpecies ??= _prototypes.EnumeratePrototypes<PlantExperimentRulePrototype>()
            .GroupBy(rule => rule.Source.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        return species != null && _rulesBySpecies.TryGetValue(species, out var rules)
            ? rules : Array.Empty<PlantExperimentRulePrototype>();
    }

    private PlantExperimentProgress State(EntityUid plant, PlantExperimentRulePrototype rule)
    {
        if (!_progress.TryGetValue(plant, out var states))
            _progress.Add(plant, states = new(StringComparer.Ordinal));
        if (!states.TryGetValue(rule.ID, out var state))
            states.Add(rule.ID, state = new());
        return state;
    }

    // Reading an analyzer or checking a queued transition must not start an experiment.
    internal PlantExperimentProgress? GetProgress(EntityUid plant, string ruleId) =>
        _progress.TryGetValue(plant, out var states) ? states.GetValueOrDefault(ruleId) : null;

    private bool Live(EntityUid plant, out Entity<PlantTrayComponent> tray)
    {
        tray = default;
        return !TerminatingOrDeleted(plant) && !EntityManager.IsQueuedForDeletion(plant) && !Paused(plant) &&
            TryComp<PlantHolderComponent>(plant, out var holder) && !holder.Dead && holder.Health > 0f &&
            _plant.TryGetTray(plant, out tray) && tray.Comp.PlantEntity == plant;
    }

    private bool Condition(EntityUid plant, Entity<PlantTrayComponent> tray, PlantExperimentRulePrototype rule) =>
        Condition(plant, tray, rule, out _, out _);

    private bool Condition(EntityUid plant, Entity<PlantTrayComponent> tray, PlantExperimentRulePrototype rule,
        out float current, out float secondary)
    {
        var c = tray.Comp;
        current = secondary = 0;
        if (rule.Kind == PlantExperimentKind.Blood)
            return (current = c.NutritionLevel) <= rule.Threshold;
        if (rule.Kind == PlantExperimentKind.Toxin)
            return (current = c.ToxinLevel) >= rule.Threshold;
        if (rule.Kind == PlantExperimentKind.Pests)
            return (current = c.PestLevel) >= rule.Threshold;
        if (rule.Kind == PlantExperimentKind.Fire)
        {
            var tr = Transform(tray.Owner);
            if (tr.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
                return false;

            var tile = _transform.GetGridTilePositionOrDefault((tray.Owner, tr), mapGrid);
            if (_atmosphere.IsHotspotActive(grid, tile))
                return true;

            // Lagoon also has anchored ESTileFire entities (stages 1-4),
            // which can genuinely burn a tile without a plasma-gas hotspot.
            // Query the exact snap-grid tile, not a radius or global fire list.
            foreach (var fire in _map.GetAnchoredEntities(grid, mapGrid, tile))
            {
                if (TerminatingOrDeleted(fire) || EntityManager.IsQueuedForDeletion(fire) ||
                    !HasComp<ESTileFireComponent>(fire) || !TryComp<FlammableComponent>(fire, out var burning))
                    continue;

                if (burning.OnFire && burning.FireStacks > 0f)
                    return true;
            }

            return false;
        }

        // Real containing atmosphere, not a threshold from the plant's genes.
        var gas = _atmosphere.GetContainingMixture(plant, true, true) ?? GasMixture.SpaceGas;
        switch (rule.Kind)
        {
            case PlantExperimentKind.Hyperzine:
                current = gas.Pressure;
                secondary = gas.TotalMoles > 0 ? gas.GetMoles(Gas.NitrousOxide) / gas.TotalMoles : 0;
                return HyperzineCondition(rule, gas) && !_plant.GetOperationalStats(plant).SleepWithoutWater;
            // SpaceGas has a placeholder 2.7 K even when there is no gas to cool the plant.
            case PlantExperimentKind.Cold:
                current = gas.Temperature;
                return gas.TotalMoles > 0f && gas.Temperature <= rule.Threshold;
            case PlantExperimentKind.Vacuum:
                return (current = gas.Pressure) <= rule.Threshold;
            default:
                return false;
        }
    }

    private static bool HyperzineCondition(PlantExperimentRulePrototype rule, GasMixture gas) =>
        gas.Pressure >= rule.Threshold && gas.TotalMoles > 0f &&
        gas.GetMoles(Gas.NitrousOxide) / gas.TotalMoles >= rule.SecondaryThreshold;

    private static bool Timed(PlantExperimentKind kind) => kind is PlantExperimentKind.Hyperzine or
        PlantExperimentKind.Blood or PlantExperimentKind.Toxin or PlantExperimentKind.Pests or
        PlantExperimentKind.Cold or PlantExperimentKind.Vacuum or PlantExperimentKind.Fire;

    private void OnReadings(Entity<PlantDataComponent> ent, ref PlantExperimentReadingsQueryEvent ev)
    {
        if (!Live(ent.Owner, out var tray))
            return;

        foreach (var rule in Rules(ent.Owner))
        {
            if (!ent.Comp.MutationPrototypes.Contains(rule.Target) ||
                !_botany.TryGetPlantComponent<PlantDataComponent>(null, rule.Target, out var target))
                continue;

            // Do not call State() or Observe() here: scanning must not start, heal,
            // accumulate, reset, or otherwise advance experimentation.
            var progress = GetProgress(ent.Owner, rule.ID);
            var duration = Math.Max(0, (int) Math.Ceiling(rule.DurationSeconds));
            var elapsed = progress?.Started is { } time
                ? (int) Math.Clamp((_timing.CurTime - time).TotalSeconds, 0, duration) : 0;
            var count = rule.Kind switch
            {
                PlantExperimentKind.Hyperzine or PlantExperimentKind.Pests => progress?.StressCycles ?? 0,
                PlantExperimentKind.Recovery => progress?.Recoveries ?? 0,
                _ => progress?.Consumed ?? 0,
            };
            var goal = rule.Kind switch
            {
                PlantExperimentKind.Hyperzine => HyperzineCycles,
                PlantExperimentKind.Pests => PestCycles,
                _ => rule.Quantity,
            };
            float current = 0, secondary = 0;
            var condition = Timed(rule.Kind) && Condition(ent.Owner, tray, rule, out current, out secondary);
            if (rule.Kind == PlantExperimentKind.Recovery && TryComp<PlantComponent>(ent.Owner, out var genes) &&
                TryComp<PlantHolderComponent>(ent.Owner, out var holder) && genes.Endurance > 0)
                current = holder.Health / genes.Endurance;

            string? pollenName = null;
            if (rule.Pollen is { } donor && _botany.TryGetPlantComponent<PlantDataComponent>(null, donor, out var pollen))
                pollenName = pollen.Name.Id;
            var queued = _pending.TryGetValue(ent.Owner, out var next) && next.ID == rule.ID;
            // Round display telemetry only, so tiny atmospheric noise doesn't make a
            // different BUI state every quarter second. The true threshold is unchanged.
            float Display(float value, bool fraction = false) => float.IsFinite(value) ? MathF.Round(value, fraction ? 3 : 1) : 0;
            ev.Readings.Add(new(target.Name.Id, rule.Kind, elapsed, duration,
                Math.Clamp(count, 0, Math.Max(goal, 0)), Math.Max(goal, 0),
                Display(current, rule.Kind == PlantExperimentKind.Recovery), rule.Threshold, Display(secondary, true), rule.SecondaryThreshold,
                condition, progress?.RecoveryArmed ?? false, queued, pollenName));
        }
    }

    private void CancelPending(EntityUid plant, PlantExperimentRulePrototype rule)
    {
        if (_pending.TryGetValue(plant, out var pending) && pending.ID == rule.ID)
            _pending.Remove(plant);
    }

    private void Observe(EntityUid plant, Entity<PlantTrayComponent> tray, bool scheduled)
    {
        foreach (var rule in Rules(plant))
        {
            var state = State(plant, rule);
            if (rule.Kind == PlantExperimentKind.Recovery)
            {
                if (TryComp<PlantComponent>(plant, out var genes) &&
                    TryComp<PlantHolderComponent>(plant, out var holder))
                    state.Recovery(holder.Health, genes.Endurance, rule.Threshold, rule.SecondaryThreshold);
                if (state.Recoveries >= rule.Quantity)
                    Queue(plant, rule);
                continue;
            }

            if (!Timed(rule.Kind))
                continue;
            // Native toxin uptake runs after this scheduled observation. Its
            // own consumption is not a failed player experiment; the next
            // scheduled pre-uptake sample decides whether exposure held.
            if (rule.Kind == PlantExperimentKind.Toxin && !scheduled)
                continue;
            var condition = Condition(plant, tray, rule);
            state.Observe(condition, _timing.CurTime);
            if (!condition)
                CancelPending(plant, rule);
            if (!state.Elapsed(_timing.CurTime, rule.DurationSeconds))
                continue;
            // Final stress and normal toxin/growth processing must run before
            // the candidate can be published. Blood counts actual metabolism.
            if (rule.Kind == PlantExperimentKind.Blood)
            {
                if (state.Consumed >= rule.Quantity)
                    Queue(plant, rule);
            }
            else if (scheduled && rule.Kind is not (PlantExperimentKind.Hyperzine or PlantExperimentKind.Pests))
                Queue(plant, rule);
        }
    }

    private void OnTray(Entity<PlantTrayComponent> ent, ref TrayUpdateEvent ev)
    {
        if (ent.Comp.PlantEntity is { } plant && Live(plant, out var tray))
            Observe(plant, tray, false);
    }

    private void OnGrow(Entity<PlantDataComponent> ent, ref PlantGrowEvent ev)
    {
        if (ev.ScheduledCycle && Live(ent.Owner, out var tray))
            Observe(ent.Owner, tray, true);
    }

    private void OnReagent(Entity<PlantDataComponent> ent, ref PlantReagentMetabolizedEvent ev)
    {
        if (!Live(ent.Owner, out var tray))
            return;
        foreach (var rule in Rules(ent.Owner))
        {
            if (rule.Kind == PlantExperimentKind.Blood)
            {
                var state = State(ent.Owner, rule);
                var eligible = ev.NutritionBefore <= rule.Threshold && ev.NutritionAfter <= rule.Threshold
                    && tray.Comp.NutritionLevel <= rule.Threshold;
                state.Observe(eligible, _timing.CurTime);
                // A later reagent within the same soil pass can invalidate a
                // just-queued mutation, even if a third reagent restores the
                // nutrient reading before Update commits it.
                if (!eligible)
                    CancelPending(ent.Owner, rule);
                if (eligible && ev.Reagent == "Blood")
                    state.Consume();
                if (state.Consumed >= rule.Quantity && state.Elapsed(_timing.CurTime, rule.DurationSeconds))
                    Queue(ent.Owner, rule);
            }
            else if (rule.Kind == PlantExperimentKind.Nothing && ev.Reagent == "Nothing")
            {
                var state = State(ent.Owner, rule);
                state.Consume();
                if (state.Consumed >= rule.Quantity)
                    Queue(ent.Owner, rule);
            }
        }
    }

    private void OnCross(Entity<PlantDataComponent> ent, ref PlantCrossPollinateEvent ev)
    {
        if (!Live(ent.Owner, out _) || ev.PollenProtoId == null)
            return;
        foreach (var rule in Rules(ent.Owner))
            if (rule.Kind == PlantExperimentKind.Cross && rule.Pollen == ev.PollenProtoId)
                Queue(ent.Owner, rule);
    }

    public bool TryHyperzineStress(EntityUid plant, PlantGrowEvent ev, PlantOperationalStats stats, GasMixture gas)
    {
        if (!ev.ScheduledCycle || stats.SleepWithoutWater || !Live(plant, out _) ||
            !TryComp<PlantComponent>(plant, out var genes))
            return false;
        var rule = Rules(plant).FirstOrDefault(r => r.Kind == PlantExperimentKind.Hyperzine);
        if (rule == null || !HyperzineCondition(rule, gas))
            return false;

        var state = State(plant, rule);
        state.Observe(true, _timing.CurTime);
        state.Stress();
        _health.AdjustsHealth(plant, -PlantExperimentProgress.HyperzineDamage(genes.Endurance, stats.RecoveryMultiplier ?? 1f));
        if (state.StressCycles >= HyperzineCycles && state.Elapsed(_timing.CurTime, rule.DurationSeconds))
            Queue(plant, rule);
        return true;
    }

    private void OnPestDamage(Entity<PlantDataComponent> ent, ref PlantPestExperimentDamageEvent ev)
    {
        if (!ev.ScheduledCycle || !Live(ent.Owner, out var tray))
            return;
        var rule = Rules(ent.Owner).FirstOrDefault(r => r.Kind == PlantExperimentKind.Pests);
        if (rule == null || !Condition(ent.Owner, tray, rule))
            return;
        var state = State(ent.Owner, rule);
        state.Observe(true, _timing.CurTime);
        state.Stress();
        ev.Override = true;
        ev.Damage = rule.SecondaryThreshold;
        if (state.StressCycles >= PestCycles && state.Elapsed(_timing.CurTime, rule.DurationSeconds))
            Queue(ent.Owner, rule);
    }

    private void Queue(EntityUid plant, PlantExperimentRulePrototype rule) => _pending.TryAdd(plant, rule);

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_pending.Count == 0)
            return;
        var pending = _pending.ToArray();
        _pending.Clear();
        foreach (var (plant, rule) in pending)
        {
            // A prototype reload during an earlier transition may have
            // invalidated this copied entry, including a one-shot cross.
            if (!_prototypes.TryIndex<PlantExperimentRulePrototype>(rule.ID, out var current) || !ReferenceEquals(current, rule))
                continue;
            if (!TerminatingOrDeleted(plant) && !EntityManager.IsQueuedForDeletion(plant) && Paused(plant))
            {
                // A pause could be raised by an earlier transition during this
                // loop, after the active queue was copied and cleared.
                _pausedPending.TryAdd(plant, rule);
                continue;
            }
            if (!Live(plant, out var tray) || MetaData(plant).EntityPrototype?.ID != rule.Source.Id ||
                !TryComp<PlantDataComponent>(plant, out var data) || !data.MutationPrototypes.Contains(rule.Target))
                continue;
            // Toxin condition was observed before native uptake; require no
            // impossible refill inside the same growth callback. Other timed
            // conditions still need to hold as the transition is committed.
            if (Timed(rule.Kind) && rule.Kind != PlantExperimentKind.Toxin && !Condition(plant, tray, rule))
                continue;
            // Eligibility may have been reset after queuing, including a
            // transient nutrition violation that has already recovered.
            var progress = GetProgress(plant, rule.ID);
            if (progress == null && rule.Kind != PlantExperimentKind.Cross)
                continue;
            if (Timed(rule.Kind) && (progress == null || !progress.Elapsed(_timing.CurTime, rule.DurationSeconds) ||
                rule.Kind == PlantExperimentKind.Blood && progress.Consumed < rule.Quantity ||
                rule.Kind == PlantExperimentKind.Hyperzine && progress.StressCycles < HyperzineCycles ||
                rule.Kind == PlantExperimentKind.Pests && progress.StressCycles < PestCycles))
                continue;
            _mutation.SpeciesChange((plant, data), rule.Target);
            Remove(plant);
        }
    }

    private void OnPaused(Entity<PlantDataComponent> ent, ref EntityPausedEvent args)
    {
        // A completed one-shot dose or a cross-pollination must survive a
        // temporary map freeze, but never execute during it or allocate a
        // retry copy of the active queue every frame while paused.
        if (_pending.Remove(ent.Owner, out var rule))
            _pausedPending.TryAdd(ent.Owner, rule);
    }

    private void OnUnpaused(Entity<PlantDataComponent> ent, ref EntityUnpausedEvent args)
    {
        if (_progress.TryGetValue(ent.Owner, out var states))
        {
            foreach (var progress in states.Values)
                progress.OffsetPausedTime(args.PausedTime);
        }

        if (_pausedPending.Remove(ent.Owner, out var queued))
            _pending.TryAdd(ent.Owner, queued);
    }

    private void ClearProgress()
    {
        _progress.Clear();
        _pending.Clear();
        _pausedPending.Clear();
    }

    private void Remove(EntityUid plant)
    {
        _progress.Remove(plant);
        _pending.Remove(plant);
        _pausedPending.Remove(plant);
    }

    private void OnDeath(Entity<PlantDataComponent> ent, ref PlantDiedEvent ev) => Remove(ent.Owner);
    private void OnTerminating(Entity<PlantDataComponent> ent, ref EntityTerminatingEvent ev) => Remove(ent.Owner);
}
