using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Popups;
using JetBrains.Annotations;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Shared.Botany.Systems;

/// <summary>
/// Handles plant analyzer scans and their user interface state.
/// </summary>
public sealed partial class PlantAnalyzerSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<PlantAnalyzerComponent>(PlantAnalyzerUiKey.Key,
            subs => subs.Event<PlantGeneMessage>(OnGeneMessage));
        SubscribeLocalEvent<PlantAnalyzerComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PlantSpeciesChangedEvent>(OnSpeciesChanged);
        SubscribeLocalEvent<PlantAnalyzerComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<PlantAnalyzerComponent, BoundUIClosedEvent>(OnUiClosed);
        SubscribeLocalEvent<PlantAnalyzerComponent, PlantAnalyzerDoAfterEvent>(OnDoAfter);
        SubscribeLocalEvent<PlantAnalyzerComponent, ItemToggledEvent>(OnToggled);
        SubscribeLocalEvent<PlantAnalyzerComponent, PlantSelectorCommittedEvent>(OnSelectorCommitted);
    }

    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private ItemSlotsSystem _selectorSlots = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly Dictionary<EntityUid, EntityUid?> _active = [];

    private void OnSpeciesChanged(ref PlantSpeciesChangedEvent args)
    {
        ReplacePlantUi(args.OldPlant, args.NewPlant, args.NewPrototype);
    }

    private void OnAfterInteract(Entity<PlantAnalyzerComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || args.Target is not { } target || !args.CanReach)
            return;

        if (!TryAnalyze(ref target, args.User, out _))
        {
            if (HasComp<PlantTrayComponent>(target))
            {
                _popup.PopupPredicted(Loc.GetString("botany-analyzer-empty-tray"), target, args.User);
                args.Handled = true;
            }

            return;
        }

        args.Handled = _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager,
            args.User,
            ent.Comp.ScanDelay,
            new PlantAnalyzerDoAfterEvent(),
            ent,
            target: target,
            used: ent)
        {
            BreakOnMove = true,
            NeedHand = true,
        });
    }

    private void OnUiClosed(Entity<PlantAnalyzerComponent> ent, ref BoundUIClosedEvent args)
    {
        if (!args.UiKey.Equals(PlantAnalyzerUiKey.Key) || args.Actor != ent.Comp.User)
            return;

        CancelPendingAnalyzerScans(ent.Owner, args.Actor);
        Stop(ent);
    }

    // Closing this analyzer is not a request to cancel unrelated timed actions.
    private void CancelPendingAnalyzerScans(EntityUid analyzer, EntityUid user)
    {
        if (!TryComp<DoAfterComponent>(user, out var actions))
            return;
        var pending = actions.DoAfters.Values.Where(scan => !scan.Completed && !scan.Cancelled &&
            scan.Args.EventTarget == analyzer && scan.Args.Event is PlantAnalyzerDoAfterEvent)
            .Select(scan => scan.Id).ToArray();
        foreach (var id in pending)
            _doAfter.Cancel(id, actions);
    }

    private void OnDoAfter(Entity<PlantAnalyzerComponent> ent, ref PlantAnalyzerDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Args.Target is not { } target ||
            TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
            return;

        // Native DoAfter checks geometric range but not accessibility through a storage
        // container. Recheck the resolved specimen before binding it or broadcasting a scan.
        // Unlike gene writes, initial scans may legitimately start with the analyzer off.
        var user = args.Args.User;
        if (!TryAnalyze(ref target, user, out var analyze) || TerminatingOrDeleted(target) ||
            EntityManager.IsQueuedForDeletion(target) || _hands.GetActiveItem(user) != ent.Owner ||
            !_blocker.CanUseHeldEntity(user, ent.Owner) || !_blocker.CanInteract(user, target) ||
            !_interaction.InRangeAndAccessible(user, target))
            return;

        // Never leave a previous holder subscribed to another player's scans.
        if (ent.Comp.User is { } oldUser && oldUser != args.Args.User)
            _ui.CloseUi(ent.Owner, PlantAnalyzerUiKey.Key, oldUser);
        ent.Comp.GeneRevision++;
        ent.Comp.Target = target;
        ent.Comp.Plant = analyze.PlantData;
        ent.Comp.PlantProtoId = analyze.PlantProtoId;
        ent.Comp.User = args.Args.User;
        Dirty(ent);

        _toggle.TryActivate(ent.Owner);
        _ui.OpenUi(ent.Owner, PlantAnalyzerUiKey.Key, args.Args.User);
        UpdateAnalyzerUi(ent);

        args.Handled = true;
        // A successful scan is authoritative. Predicted audio may skip the client
        // completion on a replay while the server's PlayPredicted excludes the actor.
        // Anchor to the holder so a held item's container cannot hide the feedback.
        if (_net.IsServer)
            _audio.PlayPvs(ent.Comp.ScanningEndSound, args.Args.User);
    }

    // A paid seed commit may atomically replace its owned snapshot/species. Update only
    // this still-open scan after the transaction; no analyzer window is closed/reopened.
    private void OnSelectorCommitted(Entity<PlantAnalyzerComponent> ent, ref PlantSelectorCommittedEvent args)
    {
        if (_net.IsClient || ent.Comp.User != args.Actor || ent.Comp.Target != args.Target ||
            !_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key, args.Actor) ||
            !CanReachScan(ent, args.Actor, args.Target))
            return;

        var target = args.Target;
        if (!TryAnalyze(ref target, args.Actor, out var analyze) || target != args.Target ||
            ent.Comp.Plant == analyze.PlantData && ent.Comp.PlantProtoId == analyze.PlantProtoId)
            return;
        ent.Comp.Plant = analyze.PlantData;
        ent.Comp.PlantProtoId = analyze.PlantProtoId;
        ent.Comp.GeneRevision++;
        Dirty(ent);
        UpdateAnalyzerUi(ent);
    }

    private bool TryAnalyze(ref EntityUid target, EntityUid user, out PlantAnalyzerAttemptEvent analyze)
    {
        analyze = new PlantAnalyzerAttemptEvent(user);
        RaiseLocalEvent(target, ref analyze);
        if (!analyze.Handled)
            return false;

        target = analyze.Target ?? target;
        return true;
    }

    private void OnToggled(Entity<PlantAnalyzerComponent> ent, ref ItemToggledEvent args)
    {
        if (args.Activated)
            return;
        if ((args.User ?? ent.Comp.User) is { } user)
            CancelPendingAnalyzerScans(ent.Owner, user);
        Stop(ent, false);
    }

    /// <summary>
    /// Updates analyzers observing a plant that changed its species.
    /// </summary>
    [PublicAPI]
    public void ReplacePlantUi(EntityUid oldPlantUid, EntityUid newPlantUid, EntProtoId newPlantProto)
    {
        foreach (var analyzerUid in _active.Keys)
        {
            if (!TryComp<PlantAnalyzerComponent>(analyzerUid, out var analyzer) || analyzer.Target != oldPlantUid)
                continue;

            analyzer.Target = newPlantUid;
            analyzer.Plant = newPlantUid;
            analyzer.PlantProtoId = newPlantProto;
            analyzer.GeneRevision++; // Quotes from the previous species must not be replayed.
            Dirty(analyzerUid, analyzer);
            UpdateAnalyzerUi((analyzerUid, analyzer));
        }
    }

    private void UpdateAnalyzerUi(Entity<PlantAnalyzerComponent> ent)
    {
        if (_net.IsClient || ent.Comp.Target is not { } target || Deleted(target) ||
            !_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key))
            return;

        if (ent.Comp.User is not { } user || !_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key, user))
            return;

        var reachable = CanReachScan(ent, user, target);
        if (!reachable && !CanObserveScan(ent, user, target))
        {
            // Keep only the already-authorized reading. Never build a new scan after
            // losing access, even if the first scan has no previous state yet.
            if (_ui.TryGetUiState<BotanyAnalyzerState>(ent.Owner, PlantAnalyzerUiKey.Key, out var last))
            {
                if (!last.IsStale)
                    _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, last.ReadOnlyCopy(++ent.Comp.GeneRevision));
            }
            else
                Stop(ent);

            return;
        }
        var state = BuildAnalyzerState(target, ent.Comp.Plant, ent.Comp.PlantProtoId, out var solution);
        state.GeneRevision = ent.Comp.GeneRevision;
        state.Bank = [.. ent.Comp.Bank];
        state.IsSeed = IsSeedSpecimen(ent.Comp, target, out _);
        if (state.IsSeed || IsLivingSpecimen(ent.Comp, target))
        {
            state.CanEdit = reachable;
            state.CanOpenSelector = reachable &&
                _selectorSlots.TryGetSlot(ent.Owner, PlantSelectorModuleComponent.SlotId, out var selectorSlot) &&
                selectorSlot.Item is { } selector && HasComp<PlantSelectorModuleComponent>(selector);
            ReadGenes(ent.Comp, state.Genes);
            if (!state.IsSeed && TryComp<PlantHolderComponent>(target, out var donor))
                state.ExtractedGenes = donor.ExtractedGenes.OrderBy(gene => gene).ToArray();
        }

        _active[ent.Owner] = solution;
        if (_ui.TryGetUiState<BotanyAnalyzerState>(ent.Owner, PlantAnalyzerUiKey.Key, out var current))
        {
            if (current.Matches(state))
                return;

            // Invalidate queued clicks after another analyzer or a mutation changes the preview.
            if (current.GeneRevision == state.GeneRevision && (current.CanEdit != state.CanEdit || !current.Genes.SequenceEqual(state.Genes) || !current.ExtractedGenes.SequenceEqual(state.ExtractedGenes)))
                state.GeneRevision = ++ent.Comp.GeneRevision;
        }

        _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, state);
    }

    private void OnShutdown(Entity<PlantAnalyzerComponent> ent, ref ComponentShutdown args)
    {
        _active.Remove(ent.Owner);
    }

    private TimeSpan _nextAccessCheck;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_active.Count == 0)
            return;

        // Include the previous tick for changes made after the analyzer ran.
        var since = _timing.CurTick - 1;
        var checkAccess = _timing.CurTime >= _nextAccessCheck;
        if (checkAccess)
            _nextAccessCheck = _timing.CurTime + TimeSpan.FromSeconds(0.25);
        foreach (var (uid, solution) in _active)
        {
            if (!TryComp<PlantAnalyzerComponent>(uid, out var analyzer) ||
                analyzer.Target is not { } target || !_ui.IsUiOpen(uid, PlantAnalyzerUiKey.Key))
            {
                _active.Remove(uid);
                continue;
            }

            if (Deleted(target) || analyzer.Plant is { } source && Deleted(source))
            {
                Stop((uid, analyzer));
                continue;
            }

            if (checkAccess || Changed(target) || Changed(solution) || analyzer.Plant != target && Changed(analyzer.Plant) ||
                analyzer.Plant == target && _plant.TryGetTray(target, out var tray) && Changed(tray.Owner))
                UpdateAnalyzerUi((uid, analyzer));
        }

        bool Changed(EntityUid? uid) =>
            uid is { } id && (Deleted(id) || MetaData(id).EntityLastModifiedTick >= since);
    }

    private void Stop(Entity<PlantAnalyzerComponent> ent, bool deactivate = true)
    {
        if (ent.Comp.Target == null && ent.Comp.Plant == null && ent.Comp.PlantProtoId == null && ent.Comp.User == null)
            return;

        ent.Comp.Target = null;
        ent.Comp.Plant = null;
        ent.Comp.PlantProtoId = null;
        ent.Comp.User = null;
        Dirty(ent);
        if (deactivate)
            _toggle.TryDeactivate(ent.Owner);

        _ui.CloseUi(ent.Owner, PlantAnalyzerUiKey.Key);
        if (!_net.IsClient)
        {
            _active.Remove(ent.Owner);
            _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, null);
        }
    }

    private BotanyAnalyzerState BuildAnalyzerState(EntityUid target, EntityUid? source, EntProtoId? prototype,
        out EntityUid? solutionUid)
    {
        solutionUid = null;
        var state = new BotanyAnalyzerState { Target = GetNetEntity(target) };
        if (TryComp<ProduceComponent>(target, out var produce))
        {
            state.IsProduce = true;
            if (_solutions.TryGetSolution(target, produce.TargetSolution, out var entity, out var solution))
            {
                solutionUid = entity.Value.Owner;
                state.HasComposition = true;
                foreach (var (reagent, amount) in solution.Contents)
                {
                    var id = reagent.Prototype;
                    state.Chemicals[id] = state.Chemicals.GetValueOrDefault(id) + amount;
                }
            }
        }

        if (source is { } snapshot && !HasComp<PlantComponent>(snapshot) ||
            !_botany.TryGetPlantComponent<PlantComponent>(source, prototype, out var plant))
            return state;

        // The analyzer's phenotype is operational; the separate gene bank still reads raw genes.
        _botany.TryGetPlantComponent<PlantAtmosphericComponent>(source, prototype, out var air);
        _botany.TryGetPlantComponent<PlantToxinsComponent>(source, prototype, out var toxins);
        _botany.TryGetPlantComponent<PlantGrowthComponent>(source, prototype, out var growth);
        _botany.TryGetPlantComponent<PlantHarvestComponent>(source, prototype, out var harvest);
        var operational = source is { } uid && !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid)
            ? _plant.GetOperationalStats((uid, plant), prototype)
            : PlantOperationalStats.Native(plant, growth, toxins, harvest, air);
        state.Traits = GetTraits(plant, operational);
        if (_botany.TryGetPlantComponent<PlantComponent>(null, prototype, out var original))
            state.Baseline = GetTraits(original);

        if (_botany.TryGetPlantComponent<PlantDataComponent>(source, prototype, out var data))
        {
            state.Name = data.Name.Id;
            foreach (var id in data.MutationPrototypes)
            {
                if (_botany.TryGetPlantComponent<PlantDataComponent>(null, id, out var mutation))
                    state.Candidates.Add(mutation.Name.Id);
            }
        }

        if (source is { } mutationSource)
            state.Mutations.AddRange(_plant.GetPlantMutationDescriptions(mutationSource).Select(m => m.Id));

        foreach (var mutation in plant.Mutations)
        {
            if (mutation.Description is { } description && !state.Mutations.Contains(description.Id))
                state.Mutations.Add(description.Id);
        }

        var multiplier = 1f;
        if (source == target && TryComp<PlantHolderComponent>(target, out var holder))
        {
            state.Growth = new AnalyzerGrowth(holder.Health, holder.Age, operational.GrowthStage(CompOrNull<PlantDormancyComponent>(target)?.GrowthAge(holder.Age) ?? holder.Age, plant.GrowthStages),
                plant.GrowthStages, _plant.GetNextHarvestAge((target, plant), operational), holder.ReadyForHarvest, holder.Dead,
                holder.MaxMutationLevel, holder.MutationMod, holder.MaxMutationMod);
            foreach (var (table, level) in holder.MutationLevels.OrderBy(entry => entry.Key.Id, StringComparer.Ordinal))
                state.MutationLevels.Add(new(table.Id, level));

            if (!holder.Dead && holder.Health > 0)
            {
                var experiments = new PlantExperimentReadingsQueryEvent(state.Experiments);
                RaiseLocalEvent(target, ref experiments);
            }

            state.Warnings.AddRange(_plant.GetPlantHealthWarnings((target, plant)));
            state.Warnings.AddRange(_plant.GetPlantWarnings((target, holder), includeReadings: true));
            if (_plant.TryGetTray((target, plant), out var tray))
            {
                multiplier = tray.Comp.TrayConsumptionMultiplier;
                if (tray.Comp.WaterLevel <= 10)
                    state.Warnings.Add(new("botany-analyzer-low-water"));
                if (tray.Comp.NutritionLevel <= 5)
                    state.Warnings.Add(new("botany-analyzer-low-nutrients"));
            }
        }

        if (_botany.TryGetPlantComponent<PlantWeedPestComponent>(source, prototype, out var weeds) &&
            weeds.WeedDamageAmount > 0)
            state.Warnings.Add(new("botany-analyzer-weeds", WeedLimit: weeds.WeedTolerance));

        state.Harvest = operational.HarvestMode ?? harvest?.HarvestRepeat;
        (float Min, float Max)? temperature = air == null ? null :
            operational.TemperatureRange(air.LowHeatTolerance, air.HighHeatTolerance);
        state.Conditions = new AnalyzerConditions(temperature?.Min, temperature?.Max,
            air?.LowPressureTolerance, air?.HighPressureTolerance, operational.ToxinsTolerance ?? toxins?.ToxinsTolerance,
            growth == null ? null : MathF.Max(0, (operational.WaterConsumption ?? growth.WaterConsumption) * multiplier),
            growth == null ? null : MathF.Max(0, (operational.NutrientConsumption ?? growth.NutrientConsumption) * multiplier));

        if (_botany.TryGetPlantComponent<PlantConsumeExudeGasComponent>(source, prototype, out var gases))
        {
            foreach (var (gas, amount) in gases.ConsumeGasses)
            {
                if (amount > 0)
                    state.Consumed.Add(gas, amount);
            }

            foreach (var (gas, amount) in gases.ExudeGasses)
            {
                state.Exuded.Add(gas, SharedPlantConsumeExudeGasSystem.GetExudedAmount(
                    gas, amount, plant.Potency, gases.ExudeGasses.Count));
            }
        }

        if (!state.IsProduce && _botany.TryGetPlantComponent<PlantChemicalsComponent>(source, prototype, out var chemicals))
        {
            // This is a forecast of the current genotype, not a resynthesis of a real fruit.
            // Live harvest context is supplied only by the server; seed snapshots have none.
            if (source is { } genetics && prototype is { } species && operational.AppliedSelectorState)
            {
                var prediction = new PlantAnalyzerChemistryForecastEvent(species, operational.Potency);
                RaiseLocalEvent(genetics, ref prediction);
                if (prediction.Amounts is { } amounts &&
                    PlantProduceChemistry.IsValidAllocation(amounts, chemicals.Chemicals, operational.Potency, out _))
                {
                    state.HasComposition = true;
                    foreach (var item in amounts)
                        if (item.Amount > 0)
                            state.Chemicals.Add(item.Id.Id, item.Amount);
                    return state;
                }
            }

            state.HasComposition = true;
            foreach (var (id, quantity) in chemicals.Chemicals)
            {
                if (!PlantProduceChemistry.TryGetNativeAmount(quantity, operational.Potency, out var amount))
                {
                    state.HasComposition = false;
                    state.Chemicals.Clear();
                    break;
                }
                if (amount > 0)
                    state.Chemicals.Add(id, amount);
            }
        }

        return state;
    }

    private static AnalyzerTraits GetTraits(PlantComponent plant, PlantOperationalStats? operational = null) =>
        new(plant.Endurance, operational?.Yield ?? plant.Yield, operational?.Lifespan ?? plant.Lifespan,
            operational?.Maturation ?? plant.Maturation, operational?.Production ?? plant.Production,
            operational?.Potency ?? plant.Potency);
}
