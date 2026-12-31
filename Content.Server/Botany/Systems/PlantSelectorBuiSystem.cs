using System.Collections.Generic;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Shared.ActionBlocker;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

/// <summary>Only this system binds a visible specimen to the current actor, held host,
/// exact module and session. Purchases require one exact server quote and real module escrow.</summary>
public sealed partial class PlantSelectorBuiSystem : EntitySystem
{
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private Content.Shared.Popups.SharedPopupSystem _uniquePopup = default!;
    [Dependency] private IPrototypeManager _feedbackPrototypes = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantSelectorPurchaseSystem _purchase = default!;
    [Dependency] private PlantSelectorMapSystem _maps = default!;
    [Dependency] private PlantSelectorPaymentSystem _payment = default!;
    [Dependency] private PlantSelectorTransitionSystem _transition = default!;
    [Dependency] private PlantSelectorEffectiveStatsSystem _effective = default!;
    [Dependency] private HarvestLimitSystem _harvestHistory = default!;

    private const PlantSelectorUiKey Key = PlantSelectorUiKey.Key;
    private readonly Dictionary<EntityUid, ScanSession> _sessions = [];
    private float _nextCheck;

    private sealed class ScanSession(EntityUid actor, EntityUid host, EntityUid module, EntityUid target, bool mounted)
    {
        public readonly EntityUid Actor = actor;
        public readonly EntityUid Host = host;
        public readonly EntityUid Module = module;
        public EntityUid Target = target;
        public readonly bool Mounted = mounted;
        public readonly string Id = Guid.NewGuid().ToString("N");
        public long Version;
        public long LastRequestId;
        public SelectorAtomicTicket? PendingAtomicPurchase;
        public GameGenomeBaseline? PendingAtomicBaseline;
        public long PendingAtomicVersion;
        public SelectorPurchaseIdentity? Identity;
        public GameGenomeBaseline? Baseline;
        public BigInteger? LastBalance;
        public BigInteger? LastStoredCents;
        public int? LastPriorHarvests;
        public float? LastReadyToxinLevel;
        public SelectorUniquePriceWire[] LastUniquePrices = [];
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorModuleComponent, AfterInteractEvent>(OnStandaloneInteract);
        Subs.BuiEvents<PlantSelectorModuleComponent>(Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnStandaloneOpened);
            subs.Event<BoundUIClosedEvent>(OnStandaloneClosed);
            subs.Event<SelectorPlanMessage>(OnStandalonePlan);
            subs.Event<SelectorUniqueStudyMessage>((Entity<PlantSelectorModuleComponent> ent, ref SelectorUniqueStudyMessage msg) => StudyUnique(ent.Owner, msg));
        });
        Subs.BuiEvents<PlantAnalyzerComponent>(Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnMountedOpened);
            // PlantAnalyzerSystem already owns BoundUIClosedEvent for this component.
            // Update clears closed mounted sessions; SessionMatches rejects closed UI immediately.
            subs.Event<SelectorPlanMessage>(OnMountedPlan);
            subs.Event<SelectorUniqueStudyMessage>((Entity<PlantAnalyzerComponent> ent, ref SelectorUniqueStudyMessage msg) => StudyUnique(ent.Owner, msg));
        });
        Subs.BuiEvents<PlantAnalyzerComponent>(PlantAnalyzerUiKey.Key,
            subs => subs.Event<SelectorOpenMessage>(OnMountedOpen));
        SubscribeLocalEvent<PlantAnalyzerComponent, PlantSelectorModuleRemovedEvent>(OnModuleRemoved);
        SubscribeLocalEvent<PlantSpeciesChangedEvent>(OnSpeciesChanged);
    }

    private void OnSpeciesChanged(ref PlantSpeciesChangedEvent args)
    {
        // Native analyzers also retarget through this event. Do not refresh here: their
        // handler order is unspecified. The confirming caller refreshes after all handlers.
        foreach (var s in _sessions.Values)
        {
            if (s.Target != args.OldPlant)
                continue;
            s.PendingAtomicPurchase?.TryConsume();
            s.PendingAtomicPurchase = null;
            s.PendingAtomicBaseline = null;
            s.Target = args.NewPlant;
        }
    }

    private void OnStandaloneInteract(Entity<PlantSelectorModuleComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target ||
            _hands.GetActiveItem(args.User) != ent.Owner)
            return;

        // The same scan event resolves a tray to its plant. Produce resolves too,
        // but the authoritative sample reader rejects it.
        var scan = new PlantAnalyzerAttemptEvent(args.User);
        RaiseLocalEvent(target, ref scan);
        if (!scan.Handled)
            return;

        var session = new ScanSession(args.User, ent.Owner, ent.Owner, scan.Target ?? target, false);
        if (Open(session))
        {
            args.Handled = true;
            // Direct selector scans run only on the server. Mounted opening uses
            // the existing analyzer scan and deliberately does not play this sound.
            _audio.PlayPvs(ent.Comp.ScanCompleteSound, args.User);
        }
    }

    // Mounted interaction is deliberately a separate button in the normal analyzer UI.
    private void OnMountedOpen(Entity<PlantAnalyzerComponent> ent, ref SelectorOpenMessage args)
    {
        if (ent.Comp.User != args.Actor || ent.Comp.Target is not { } target || !IsLive(target) ||
            ent.Comp.GeneRevision != args.GeneRevision || GetNetEntity(target) != args.Target ||
            !_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key, args.Actor) ||
            !_slots.TryGetSlot(ent.Owner, PlantSelectorModuleComponent.SlotId, out var slot) ||
            slot.Item is not { } module)
            return;

        Open(new ScanSession(args.Actor, ent.Owner, module, target, true));
    }

    private void OnModuleRemoved(EntityUid host, PlantAnalyzerComponent component, PlantSelectorModuleRemovedEvent args)
    {
        if (_sessions.TryGetValue(host, out var session))
            Close(session);
    }

    private void OnStandaloneOpened(Entity<PlantSelectorModuleComponent> ent, ref BoundUIOpenedEvent args) =>
        CheckOpened(ent.Owner, args.Actor);

    private void OnMountedOpened(Entity<PlantAnalyzerComponent> ent, ref BoundUIOpenedEvent args) =>
        CheckOpened(ent.Owner, args.Actor);

    private void CheckOpened(EntityUid host, EntityUid actor)
    {
        if (!_sessions.TryGetValue(host, out var session) || session.Actor != actor || !CanAccess(session))
            _ui.CloseUi(host, Key, actor);
    }

    private void OnStandaloneClosed(Entity<PlantSelectorModuleComponent> ent, ref BoundUIClosedEvent args) =>
        CheckClosed(ent.Owner, args.Actor);

    private void CheckClosed(EntityUid host, EntityUid actor)
    {
        if (_sessions.TryGetValue(host, out var session) && session.Actor == actor &&
            !_ui.IsUiOpen(host, Key, actor))
        {
            _sessions.Remove(host);
            if (IsLive(host))
                _ui.SetUiState(host, Key, null);
        }
    }

    private bool Open(ScanSession session)
    {
        if (!CanAccess(session) || !TryRead(session, out var view, out var baseline))
            return false;

        if (_sessions.TryGetValue(session.Host, out var previous))
            Close(previous);
        _sessions.Add(session.Host, session);
        if (!Refresh(session, view, baseline))
        {
            Close(session);
            return false;
        }
        // Snapshot is prepared after the old actor was closed and before opening this actor.
        if (_ui.TryOpenUi(session.Host, Key, session.Actor))
            return true;

        Close(session);
        return false;
    }

    private bool CanAccess(ScanSession s)
    {
        if (!IsLive(s.Actor) || !HasComp<ActorComponent>(s.Actor) || !IsLive(s.Host) ||
            !IsLive(s.Module) || !IsLive(s.Target) || !HasComp<PlantSelectorModuleComponent>(s.Module) ||
            _hands.GetActiveItem(s.Actor) != s.Host || !_blocker.CanUseHeldEntity(s.Actor, s.Host) ||
            !_blocker.CanInteract(s.Actor, s.Target) || !_interaction.InRangeAndAccessible(s.Actor, s.Target))
            return false;

        if (!s.Mounted)
            return s.Host == s.Module;

        return TryComp<PlantAnalyzerComponent>(s.Host, out var analyzer) && analyzer.User == s.Actor &&
            analyzer.Target == s.Target && _ui.IsUiOpen(s.Host, PlantAnalyzerUiKey.Key, s.Actor) &&
            _slots.TryGetSlot(s.Host, PlantSelectorModuleComponent.SlotId, out var slot) &&
            slot.Item == s.Module;
    }

    private bool IsLive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private void Close(ScanSession s)
    {
        if (!_sessions.TryGetValue(s.Host, out var current) || !ReferenceEquals(current, s))
            return;
        _sessions.Remove(s.Host);
        if (!IsLive(s.Host))
            return;
        _ui.CloseUi(s.Host, Key, s.Actor);
        _ui.SetUiState(s.Host, Key, null);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _nextCheck -= frameTime;
        if (_nextCheck > 0)
            return;
        _nextCheck = 0.5f;

        foreach (var s in _sessions.Values.ToArray())
        {
            if (!_ui.IsUiOpen(s.Host, Key, s.Actor) || !CanAccess(s) ||
                !TryRead(s, out var view, out var baseline) || !Refresh(s, view, baseline))
                Close(s);
        }
    }

    private bool TryRead(ScanSession s, [NotNullWhen(true)] out SelectorPurchaseView? view,
        [NotNullWhen(true)] out GameGenomeBaseline? baseline)
    {
        baseline = null;
        if (!_purchase.TryReadView(s.Target, out view, out _))
            return false;

        EntityUid? genetics = view.GeneticsUid is { } uid ? new EntityUid(uid) : null;
        try
        {
            return GameGenomeAdapter.TryRead(_botany, EntityManager, genetics,
                new EntProtoId(view.Map.SpeciesId), out baseline) && baseline != null;
        }
        catch (OverflowException)
        {
            // Invalid (non-finite or out of decimal range) gene data: do not advertise a fake sample.
            return false;
        }
    }

    private int? ReadPriorHarvests(SelectorPurchaseView view) =>
        view.GeneticsUid == view.SpecimenUid ? _harvestHistory.ReadCompletedHarvests(new EntityUid(view.SpecimenUid)) : null;

    private float? ReadReadyToxinLevel(SelectorPurchaseView view) =>
        view.GeneticsUid == view.SpecimenUid ? _harvestHistory.ReadReadyToxinLevel(new EntityUid(view.SpecimenUid)) : null;

    private bool Refresh(ScanSession s, SelectorPurchaseView view, GameGenomeBaseline baseline)
    {
        // A mounted device uses the exact module in its socket, never the analyzer's storage.
        // A fractional residue is physical stock, but prices spend only whole units.
        BigInteger? balance = null;
        BigInteger? exactStockCents = null;
        if (_payment.TryReadStoredExact(s.Module, out var storedCents) && storedCents >= 0 &&
            _payment.TryGetAvailable(s.Module, out var units) && units >= 0 &&
            units == storedCents / 100)
        {
            balance = units;
            exactStockCents = storedCents;
        }

        var priorHarvests = ReadPriorHarvests(view);
        var toxinLevel = ReadReadyToxinLevel(view);
        // Quotes are authoritative, immutable for this map/round and free to read.
        var uniquePrices = view.Map.Nodes.Where(n => n.Kind == NodeKind.Unique && !view.Owned.Contains(n.Id))
            .OrderBy(n => n.Id, StringComparer.Ordinal)
            .Select(n => _maps.QuoteUnique(view, new SelectorPurchaseRequest(view.Identity, [n.Id], null)))
            .OfType<SelectorUniqueQuote>()
            .SelectMany(q => q.CostCents.Select(c => new SelectorUniquePriceWire(q.Node, c.Key, c.Value)))
            .ToArray();
        var old = s.Baseline;
        if (s.Identity == view.Identity && old != null && old.Stats == baseline.Stats &&
            old.NameLocId == baseline.NameLocId && RecipesEqual(old.Recipe, baseline.Recipe) &&
            s.LastBalance == balance && s.LastStoredCents == exactStockCents && s.LastPriorHarvests == priorHarvests &&
            s.LastReadyToxinLevel == toxinLevel && s.LastUniquePrices.SequenceEqual(uniquePrices))
            return true;

        // Four implemented operational stats are real current readings; other calculated
        // terms remain forecast only. Actual fruit chemistry uses native amounts and the
        // approved exact group redistribution (or the same native fallback).
        var current = baseline.Stats;
        decimal? food = null;
        decimal? other = null;
        var chemistryUnavailable = false;
        try
        {
            if (view.GeneticsUid is { } uid && _effective.TryGetStats(new EntityUid(uid),
                new EntProtoId(view.Map.SpeciesId), out var applied) && applied.AppliedSelectorState)
            {
                current = current with { Yield = applied.Yield, Potency = (decimal)applied.Potency,
                    Maturation = (decimal)applied.Maturation, Production = (decimal)applied.Production,
                    Lifespan = applied.Lifespan is { } life ? (decimal)life : current.Lifespan,
                    HarvestMode = current.HarvestMode == null ? null : applied.HarvestMode ?? current.HarvestMode,
                    WaterConsumption = current.WaterConsumption == null ? null : (decimal?)applied.WaterConsumption ?? current.WaterConsumption,
                    NutrientConsumption = current.NutrientConsumption == null ? null : (decimal?)applied.NutrientConsumption ?? current.NutrientConsumption,
                    ToxinsTolerance = current.ToxinsTolerance == null ? null : (decimal?)applied.ToxinsTolerance ?? current.ToxinsTolerance,
                    RecoveryMultiplier = current.RecoveryMultiplier == null ? null : (decimal?)applied.RecoveryMultiplier ?? current.RecoveryMultiplier,
                    TemperatureRangeK = current.TemperatureRangeK + (decimal?)(applied.TemperatureRangeBonusK ?? 0f) };
            }
            if (baseline.Recipe != null)
            {
                var chemistry = GameGenomeAdapter.ForecastObservedToxins(baseline, view.Map, LearnedGenome.ForMap(view.Map, view.Owned, view.HarvestSingleOverride, view.HarvestModeOverride), priorHarvests, toxinLevel);
                if ((float)chemistry.Projected.Potency == (float)current.Potency)
                {
                    food = chemistry.ProjectedFoodTotal;
                    other = chemistry.ProjectedOtherTotal;
                    chemistryUnavailable = chemistry.ChemistryAllocationUnavailable;
                }
                else
                {
                    // Same fail-closed path as the produce boundary if the operational
                    // provider did not accept the selected potency.
                    var native = baseline.Recipe.Select(r => (r.Food, Amount: r.Quantity.GetAmount((float)current.Potency).Value)).ToArray();
                    var nativeTotal = native.Sum(r => (long)r.Amount);
                    if (native.All(r => r.Amount >= 0) && nativeTotal <= int.MaxValue)
                    {
                        food = native.Where(r => r.Food).Sum(r => r.Amount / 100m);
                        other = native.Where(r => !r.Food).Sum(r => r.Amount / 100m);
                    }
                    chemistryUnavailable = true;
                }
            }
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentException or InvalidOperationException)
        {
            return false;
        }

        var state = new BotanySelectorState
        {
            SessionId = s.Id, Target = GetNetEntity(s.Target), RoundSeed = view.Identity.RoundSeed,
            SpeciesId = view.Identity.SpeciesId, Revision = view.Identity.Revision, StateVersion = ++s.Version,
            NameLocId = baseline.NameLocId, Nodes = view.Map.Nodes.Select(NodeWire).ToArray(),
            Edges = view.Map.Edges.Select(e => new SelectorEdgeWire(e.From, e.To)).ToArray(),
            Owned = view.Owned.Order(StringComparer.Ordinal).ToArray(),
            HarvestSingleOverride = view.HarvestSingleOverride,
            HarvestModeOverride = view.HarvestModeOverride,
            Baseline = Wire(baseline.Stats), Current = Wire(current),
            Recipe = baseline.Recipe?.Select(SelectorRecipeWire.FromRecipe).ToArray(),
            CurrentFoodTotal = (double?)food, CurrentOtherTotal = (double?)other, PriorHarvests = priorHarvests,
            ReadyToxinLevel = toxinLevel, UniquePrices = uniquePrices,
            CurrentChemistryAllocationUnavailable = chemistryUnavailable,
            PaymentAvailable = balance.HasValue, AvailableMutagen = balance?.ToString(CultureInfo.InvariantCulture),
            StoredMutagenCents = exactStockCents?.ToString(CultureInfo.InvariantCulture), CanPurchase = balance.HasValue,
        };
        s.Identity = view.Identity;
        s.Baseline = baseline;
        s.LastBalance = balance;
        s.LastStoredCents = exactStockCents;
        s.LastPriorHarvests = priorHarvests;
        s.LastReadyToxinLevel = toxinLevel;
        s.LastUniquePrices = uniquePrices;
        _ui.SetUiState(s.Host, Key, state);
        return true;
    }

    private static bool RecipesEqual(IReadOnlyList<RecipeEntry>? a, IReadOnlyList<RecipeEntry>? b) =>
        a == null ? b == null : b != null && a.SequenceEqual(b);

    private static SelectorStatsWire Wire(GamePlantStats s) => new((double)s.Yield, (double)s.Potency,
        (double)s.Maturation, (double)s.Production, (double)s.Lifespan, (double)s.Endurance,
        (double?)s.WaterConsumption, (double?)s.NutrientConsumption, (double?)s.ToxinsTolerance,
        s.HarvestMode, s.ExistingSeedlessTrait, (double?)s.FreshnessMinutes, (double?)s.SeedsPerHarvest, (double?)s.RecoveryMultiplier, (double?)s.TemperatureRangeK);

    private SelectorNodeWire NodeWire(GenomeNode node)
    {
        var name = node.Id;
        var description = string.Empty;
        var loc = false;
        var descriptionLoc = false;
        if (node.PropertyId is { } property && EffectCatalog.ById.TryGetValue(property, out var effect))
        {
            name = effect.NameLocId;
            description = effect.DescriptionLocId;
            loc = descriptionLoc = true;
        }
        else if (node.TargetSpeciesId is { } target &&
                 _botany.TryGetPlantComponent<PlantDataComponent>(null, new EntProtoId(target), out var data))
        {
            name = data.Name.Id;
            loc = true;
        }

        return new(node.Id, (SelectorWireKind)node.Kind, node.Position.Arm, node.Position.Ring,
            node.Position.AngleTenths, node.Position.Radius, node.PropertyId, node.TargetSpeciesId, name, loc, description, descriptionLoc);
    }

    private void StudyUnique(EntityUid host, SelectorUniqueStudyMessage message)
    {
        if (!_sessions.TryGetValue(host, out var session) || session.Actor != message.Actor ||
            session.Id != message.Session || session.Version != message.Version ||
            !CanAccess(session) || !_ui.IsUiOpen(host, Key, session.Actor) ||
            !TryRead(session, out var view, out var baseline) || view.Identity.Revision != message.Revision)
            return;
        var target = session.Target;
        var context = new SelectorPaymentContext(session.Actor, host, session.Module, target, session.Module);
        bool Valid(SelectorPaymentContext binding) => binding == context &&
            _sessions.TryGetValue(host, out var current) && ReferenceEquals(current, session) &&
            session.Version == message.Version && session.Target == target && CanAccess(session) &&
            _ui.IsUiOpen(host, Key, session.Actor) && TryRead(session, out var now, out var currentBaseline) &&
            now.Identity == view.Identity && BaselineMatches(baseline, currentBaseline);
        if (!view.Map.NodesById.TryGetValue(message.Node, out var node) || node.Kind != NodeKind.Unique ||
            view.Owned.Contains(message.Node))
            return;
        var displayed = session.LastUniquePrices.Where(price => price.NodeId == message.Node).ToArray();
        if (displayed.Length == 0)
            return;
        var synthesis = node.PropertyId == "synthesis";
        if (synthesis)
        {
            if (message.Reagent == null || baseline.Recipe == null ||
                !SelectiveSynthesisCurve.TryCreate(baseline.Recipe, message.Reagent, out _))
                return;
        }
        else if (message.Reagent != null)
            return;
        var request = new SelectorPurchaseRequest(view.Identity, [message.Node], null);
        var ticket = _atomic.QuoteUnique(context, request, Valid);
        // Failure or shortage remains a read-only operation.
        if (ticket == null)
        {
            if (Valid(context) && _atomic.ReadUniqueShortage(context, request) is { } missing &&
                _feedbackPrototypes.TryIndex<Content.Shared.Chemistry.Reagent.ReagentPrototype>(missing.Reagent, out var reagent))
                _uniquePopup.PopupCursor(Loc.GetString("plant-selector-unique-missing",
                    ("name", reagent.LocalizedName), ("amount", missing.Amount.ToString())), session.Actor,
                    Content.Shared.Popups.PopupType.SmallCaution);
            return;
        }
        // The message is bound to this server-owned snapshot version. Never reserve a
        // price other than the one sent in that version, even if a fresh quote differs.
        if (!displayed.SequenceEqual(ticket.Quote.CostCents.Select(c =>
                new SelectorUniquePriceWire(ticket.Quote.Node, c.Key, c.Value))))
        {
            ticket.Consume();
            return;
        }
        if (_atomic.ExecuteUnique(ticket, Valid, _transition, message.Reagent) != SelectorAtomicStatus.Committed)
            return;

        // Like an ordinary commit, a unique study can replace seed data. Rebind
        // the mounted analyzer after the transaction, before reading its new state.
        if (session.Mounted && IsLive(session.Host))
        {
            var changed = new PlantSelectorCommittedEvent(session.Actor, session.Target);
            RaiseLocalEvent(session.Host, ref changed);
        }

        if (!CanAccess(session) || !TryRead(session, out var updated, out var updatedBaseline) ||
            !Refresh(session, updated, updatedBaseline))
            Close(session);
    }

    private void OnStandalonePlan(Entity<PlantSelectorModuleComponent> ent, ref SelectorPlanMessage args) =>
        OnPlan(ent.Owner, args);

    private void OnMountedPlan(Entity<PlantAnalyzerComponent> ent, ref SelectorPlanMessage args) =>
        OnPlan(ent.Owner, args);

    private void OnPlan(EntityUid host, SelectorPlanMessage msg)
    {
        if (!_sessions.TryGetValue(host, out var s) || !SessionMatches(s, msg))
            return;
        // A confirmation intentionally reuses the already-issued quote request ID.
        if (!msg.Confirm && msg.RequestId <= s.LastRequestId)
            return;
        if (!TryRead(s, out var view, out var baseline))
        {
            Close(s);
            return;
        }

        var reply = new SelectorQuoteMessage
        {
            RequestId = msg.RequestId, SessionId = s.Id, Target = GetNetEntity(s.Target),
            RoundSeed = view.Identity.RoundSeed, SpeciesId = view.Identity.SpeciesId,
            Revision = view.Identity.Revision,
        };

        // Both study gestures confirm the exact displayed ordered steps and price.
        // The separate quote + confirm protocol is still supported for legacy requests.
        if (msg.Confirm || msg.ExecuteImmediately)
        {
            var immediate = msg.ExecuteImmediately && !msg.Confirm;
            if (msg.ExecuteImmediately && !immediate)
            {
                reply.Confirmation = true;
                reply.Error = SelectorAtomicStatus.InvalidIntent.ToString();
                _ui.ServerSendUiMessage(host, Key, reply, s.Actor);
                return;
            }
            // The one-request purchase uses the most recent authoritative balance / baseline.
            // Its StateVersion must still match; refresh can invalidate a stale request.
            if ((immediate || s.LastPriorHarvests != ReadPriorHarvests(view)) && !Refresh(s, view, baseline))
            {
                Close(s);
                return;
            }
            if (immediate && !TryIssueAtomicQuote(host, msg, s.Module, _payment, out var proposal, out var reason))
            {
                reply.Confirmation = true;
                reply.Error = reason ?? (proposal?.Quote is { Accepted: true }
                    ? SelectorAtomicStatus.QuoteChanged.ToString()
                    : proposal?.Quote?.Error.ToString() ?? proposal?.Error.ToString() ?? SelectorAtomicStatus.InvalidIntent.ToString());
                if (SessionMatches(s, msg))
                    _ui.ServerSendUiMessage(host, Key, reply, s.Actor);
                return;
            }
            // Issue and consume the same server-owned one-use ticket in this handler.
            // Full atomic revalidation, physical reserve, reversible staging and seal remain unchanged.
            var result = ConfirmAtomicQuote(host, msg, _transition, _transition, immediate);
            reply.Confirmation = true;
            reply.Committed = result.Committed;
            reply.Accepted = result.Committed;
            reply.Error = result.Quote?.Quote is { Accepted: false } rejected ? rejected.Error.ToString()
                : result.Quote is { Ready: false } preparation ? preparation.Error.ToString()
                : result.Status.ToString();

            if (result.Committed)
            {
                // Both mutation and physical debit are sealed. Notification callbacks are
                // post-commit, never part of the critical section.
                if (s.Mounted && IsLive(s.Host))
                {
                    var changed = new PlantSelectorCommittedEvent(s.Actor, s.Target);
                    RaiseLocalEvent(s.Host, ref changed);
                }

                if (!CanAccess(s) || !TryRead(s, out var committedView, out var committedBaseline) ||
                    !Refresh(s, committedView, committedBaseline))
                {
                    Close(s);
                    return;
                }
            }

            // Failures return a rejection before any deferred physical refund/UI refresh.
            // A successful client waits for the new bound state, never debits locally.
            if (SessionMatches(s, msg))
                _ui.ServerSendUiMessage(host, Key, reply, s.Actor);
            return;
        }

        if (!Refresh(s, view, baseline))
        {
            Close(s);
            return;
        }

        var issued = TryIssueAtomicQuote(host, msg, s.Module, _payment, out var resultQuote,
            out var failureReason);
        reply.Error = failureReason ?? (resultQuote?.Quote?.Error.ToString() ??
            resultQuote?.Error.ToString() ?? SelectorPrepareError.PaymentUnavailable.ToString());
        if (resultQuote?.Quote is { } quote)
        {
            reply.Accepted = issued;
            if (!issued && quote.Accepted && failureReason == null)
                reply.Error = SelectorAtomicStatus.QuoteChanged.ToString();
            reply.Cost = quote.Cost.ToString(CultureInfo.InvariantCulture);
            reply.Steps = quote.Steps.Select(step => new SelectorStepWire(step.NodeId,
                step.Cost.ToString(CultureInfo.InvariantCulture))).ToArray();
            reply.NewOwned = quote.NewOwned.ToArray();
            reply.TargetSpeciesId = quote.TargetSpeciesId;
            reply.ExpectedQuoteMatches = issued;
            if (quote.Accepted && quote.TargetSpeciesId == null)
            {
                try
                {
                    var forecast = GameGenomeAdapter.ForecastObservedToxins(baseline, view.Map,
                        LearnedGenome.ForMap(view.Map, view.Owned.Concat(quote.NewOwned), harvestMode:
                            SelectorHarvestOrder.AfterPurchaseMode(view.Map, view.Owned, quote.NewOwned,
                                view.HarvestModeOverride, view.HarvestSingleOverride)), ReadPriorHarvests(view), ReadReadyToxinLevel(view));
                    reply.Projected = Wire(forecast.Projected);
                    reply.ProjectedFoodTotal = (double?)forecast.ProjectedFoodTotal;
                    reply.ProjectedOtherTotal = (double?)forecast.ProjectedOtherTotal;
                    reply.PendingEffects = forecast.PendingGameplayEffects.Select(effect => effect.EffectId)
                        .Distinct(StringComparer.Ordinal).ToArray();
                }
                catch (Exception ex) when (ex is ArgumentException or OverflowException or InvalidOperationException)
                {
                    // Price stays authoritative, inconsistent projected stats remain unavailable.
                }
            }
        }

        if (SessionMatches(s, msg))
            _ui.ServerSendUiMessage(host, Key, reply, s.Actor);
    }
}
