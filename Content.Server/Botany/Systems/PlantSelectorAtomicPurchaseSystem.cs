using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

/// <summary>Server-only, not a network handler. Existing packets/plants are changed through
/// a reversible selector state assignment, never by writing ordinary genes.</summary>
public sealed partial class PlantSelectorAtomicPurchaseSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private PlantSelectorPurchaseSystem _purchase = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private PlantChemicalsSystem _chemistry = default!;
    private readonly List<PlantChemicalsSystem.SynthesisPlan> _synthesisPublish = [];

    private static readonly SoundPathSpecifier StudyCompleteSound = new(
        "/Audio/Machines/high_tech_confirm.ogg", AudioParams.Default.WithVolume(-8f));

    private readonly HashSet<EntityUid> _busy = [];
    // Component removal can invoke game events, so failed empty staging components
    // are removed on a later update, never between escrow and state publication.
    private readonly List<Cleanup> _cleanup = [];
    private sealed record Cleanup(EntityUid Owner, PlantSelectorStateComponent State,
        string Round, string Species, HashSet<string> Original, HashSet<string> Values, bool? HarvestOverride, HarvestType? HarvestMode);

    internal SelectorAtomicResult Execute(SelectorAtomicTicket ticket, Func<bool> sessionValid,
        ISelectorFreshSeedStager? freshSeeds = null, ISelectorTransitionStager? transitions = null)
    {
        if (!_net.IsServer)
            return new(SelectorAtomicStatus.InvalidIntent);

        var specimen = ticket.Context.Specimen;
        if (!_busy.Add(specimen))
        {
            ticket.TryConsume();
            return new(SelectorAtomicStatus.Busy);
        }

        try
        {
            var result = SelectorAtomicCoordinator.Execute(ticket, sessionValid,
                () => _purchase.PrepareCommit(specimen, ticket.Context.Source, ticket.Request, ticket.Payment),
                () => _purchase.PrepareReservedRequirements(specimen, ticket.Request),
                quote => Stage(specimen, ticket.Request.Expected, quote, freshSeeds, transitions));
            // Component removal can raise lifecycle events. Renewal is deliberately after
            // both seals and disposal, before any post-commit publication/feedback callbacks.
            if (result.Committed)
                RenewSamplingAfterCommit(ticket);
            // Every reservation and logical mutation has already sealed or disposed. Only
            // now can the game publish replacement entities and immediately retarget UI.
            if ((transitions as PlantSelectorTransitionSystem ?? freshSeeds as PlantSelectorTransitionSystem) is { } actual)
                actual.PublishCompleted();
            if (result.Committed)
                PlayStudyCompleteSound(ticket.Context.Host, ticket.Context.Actor);
            return result;
        }
        finally
        {
            _busy.Remove(specimen);
        }
    }

    /// <summary>A genuinely learned node renews the opportunity to cut a sample from the
    /// exact living parent. No wounds, genes, age, seed snapshots, or species transition
    /// are changed. This is post-commit and must never turn a sealed purchase into a failure.</summary>
    private void RenewSamplingAfterCommit(SelectorAtomicTicket ticket)
    {
        var specimen = ticket.Context.Specimen;
        if (ticket.TargetSpeciesId != null || ticket.NewOwned.Count == 0 || !IsLive(specimen) ||
            !HasComp<PlantTraitSampledComponent>(specimen))
            return;

        try
        {
            // TryReadView is the same authoritative validation used to buy: a live, healthy
            // plant with a tray that actually holds it, or a separately owned seed snapshot.
            // The latter is excluded here. Revalidate exact round/species and actual acquired IDs.
            if (_purchase.TryReadView(specimen, out var view, out _) && MatchesLivingStudy(ticket, view))
                RemComp<PlantTraitSampledComponent>(specimen);
        }
        catch (Exception e)
        {
            // The transaction has already committed. Do not retry the payment or remove a
            // component on another entity if a post-publication lifecycle callback fails.
            Log.Warning($"Selector sampling renewal unavailable: {e}");
        }
    }

    private static bool MatchesLivingStudy(SelectorAtomicTicket ticket, SelectorPurchaseView view) =>
        ticket.TargetSpeciesId == null && ticket.NewOwned.Count > 0 &&
        view.SpecimenUid == ticket.Context.Specimen.Id && view.GeneticsUid == view.SpecimenUid &&
        view.Identity.RoundSeed == ticket.Request.Expected.RoundSeed &&
        view.Identity.SpeciesId == ticket.Request.Expected.SpeciesId && ticket.NewOwned.All(view.Owned.Contains);

    // Post-publication only: no sound or exception can enter the reversible
    // stage, debit, or seal. One cue for the entire successful one-use ticket.
    private void PlayStudyCompleteSound(EntityUid host, EntityUid actor)
    {
        try
        {
            if (IsLive(host) && IsLive(actor))
                _audio.PlayEntity(StudyCompleteSound, actor, host);
        }
        catch (Exception e)
        {
            Log.Warning($"Selector study feedback unavailable: {e}");
        }
    }

    private ISelectorStagedMutation? Stage(EntityUid specimen, SelectorPurchaseIdentity identity,
        PurchaseQuote quote, ISelectorFreshSeedStager? freshSeeds, ISelectorTransitionStager? transitions, string? synthesisReagent = null)
    {
        if (!_purchase.TryReadView(specimen, out var view, out _) ||
            view.Identity != identity)
            return null;

        if (quote.NewOwned.Contains("unique-synthesis") != (synthesisReagent != null))
            return null;

        if (quote.TargetSpeciesId is { } target)
        {
            // Existing SpeciesChange is not reversible. Only a separate, verified staging
            // adapter may support such a transition, and it must never award old node IDs.
            if (quote.NewOwned.Count != 0 || transitions == null)
                return null;
            if (transitions.TryStage(view, target, out var staged) && staged != null)
                return staged;
            staged?.Dispose();
            return null;
        }

        if (quote.NewOwned.Count == 0)
            return null;

        var next = new HashSet<string>(view.Owned, StringComparer.Ordinal);
        next.UnionWith(quote.NewOwned);
        var nextHarvestMode = SelectorHarvestOrder.AfterPurchaseMode(view.Map, view.Owned, quote.NewOwned,
            view.HarvestModeOverride, view.HarvestSingleOverride);
        var nextHarvestOverride = SelectorHarvestOrder.LegacyBit(nextHarvestMode);

        if (view.GeneticsUid is not { } geneticUid)
        {
            // Never call EnsureEditableSeedSnapshot for a fresh packet here:
            // it immediately publishes PlantData and Dirties the visible packet.
            if (freshSeeds == null)
                return null;
            if (!freshSeeds.TryStageFreshSeedSnapshot(view, out var candidate, out var staged) || staged == null)
            {
                staged?.Dispose();
                return null;
            }

            try
            {
                var stageState = EnsureComp<PlantSelectorStateComponent>(candidate);
                stageState.RoundSeed = view.Map.RoundSeed;
                stageState.SpeciesId = view.Map.SpeciesId;
                stageState.OwnedNodes = next;
                stageState.HarvestSingleOverride = nextHarvestOverride;
                stageState.HarvestModeOverride = nextHarvestMode;
                // The candidate is invisible through the real packet until the
                // staging adapter's pure CAS. Its rollback deletes the candidate.
                return WithSynthesis(candidate, view.Map.SpeciesId, staged, synthesisReagent);
            }
            catch
            {
                staged.Dispose();
                throw;
            }
        }

        var owner = new EntityUid(geneticUid);
        if (!IsLive(owner) || !HasComp<PlantComponent>(owner))
            return null;

        // A newly attached neutral state is created before escrow. This has no
        // learned effects. Defer removal on failure to avoid component lifecycle
        // callbacks inside the transaction.
        var created = !TryComp<PlantSelectorStateComponent>(owner, out var state);
        state ??= EnsureComp<PlantSelectorStateComponent>(owner);
        return WithSynthesis(owner, view.Map.SpeciesId,
            new ExistingNodeStage(this, owner, state, created, view.Map.RoundSeed, view.Map.SpeciesId, next,
                nextHarvestOverride, nextHarvestMode), synthesisReagent);
    }

    private ISelectorStagedMutation? WithSynthesis(EntityUid owner, string species,
        ISelectorStagedMutation stage, string? reagent)
    {
        if (reagent == null)
            return stage;
        var plan = _chemistry.PrepareSynthesis(owner, new Robust.Shared.Prototypes.EntProtoId(species), reagent);
        if (plan != null)
            return new SynthesisStage(this, plan, stage);
        stage.Dispose();
        return null;
    }

    private sealed class SynthesisStage(PlantSelectorAtomicPurchaseSystem system,
        PlantChemicalsSystem.SynthesisPlan plan, ISelectorStagedMutation inner) : ISelectorStagedMutation
    {
        private bool _applied;
        private bool _sealed;
        public bool IsCurrent() => !_applied && inner.IsCurrent() && system._chemistry.IsSynthesisCurrent(plan);
        public bool TryApply()
        {
            if (!IsCurrent() || !system._chemistry.TryApplySynthesis(plan))
                return false;
            _applied = true;
            if (inner.TryApply())
                return true;
            system._chemistry.RollbackSynthesis(plan);
            _applied = false;
            return false;
        }
        public void Seal()
        {
            inner.Seal();
            _sealed = true;
            system._synthesisPublish.Add(plan);
        }
        public void Dispose()
        {
            if (_applied && !_sealed)
                system._chemistry.RollbackSynthesis(plan);
            inner.Dispose();
            _applied = false;
        }
    }

    private bool IsLive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        foreach (var plan in _synthesisPublish)
            _chemistry.PublishSynthesis(plan);
        _synthesisPublish.Clear();
        if (_cleanup.Count == 0)
            return;
        var pending = _cleanup.ToArray();
        _cleanup.Clear();
        foreach (var item in pending)
        {
            // A retry can already have committed on this same component. Never
            // remove subsequently acquired progress or a replaced component.
            if (IsLive(item.Owner) && TryComp<PlantSelectorStateComponent>(item.Owner, out var state)
                && ReferenceEquals(state, item.State) && state.RoundSeed == item.Round &&
                state.SpeciesId == item.Species && ReferenceEquals(state.OwnedNodes, item.Original) &&
                state.OwnedNodes.SetEquals(item.Values) && state.HarvestSingleOverride == item.HarvestOverride &&
                state.HarvestModeOverride == item.HarvestMode)
                RemComp<PlantSelectorStateComponent>(item.Owner);
        }
    }

    private sealed class ExistingNodeStage : ISelectorStagedMutation
    {
        private readonly PlantSelectorAtomicPurchaseSystem _system;
        private readonly EntityUid _owner;
        private readonly PlantSelectorStateComponent _state;
        private readonly bool _created;
        private readonly string _round;
        private readonly string _species;
        private readonly HashSet<string> _original;
        private readonly HashSet<string> _values;
        private readonly string _nextRound;
        private readonly string _nextSpecies;
        private readonly HashSet<string> _next;
        private readonly bool? _harvestOverride;
        private readonly bool? _nextHarvestOverride;
        private readonly HarvestType? _harvestMode;
        private readonly HarvestType? _nextHarvestMode;
        private bool _applied;
        private bool _sealed;
        private bool _disposed;

        public ExistingNodeStage(PlantSelectorAtomicPurchaseSystem system, EntityUid owner,
            PlantSelectorStateComponent state, bool created, string round, string species, HashSet<string> next,
            bool? nextHarvestOverride, HarvestType? nextHarvestMode)
        {
            _system = system;
            _owner = owner;
            _state = state;
            _created = created;
            _round = state.RoundSeed;
            _species = state.SpeciesId;
            _original = state.OwnedNodes;
            _values = new(_original, StringComparer.Ordinal);
            _nextRound = round;
            _nextSpecies = species;
            _next = next;
            _harvestOverride = state.HarvestSingleOverride;
            _nextHarvestOverride = nextHarvestOverride;
            _harvestMode = state.HarvestModeOverride;
            _nextHarvestMode = nextHarvestMode;
        }

        public bool IsCurrent() => !_disposed && !_applied && _system.IsLive(_owner) &&
            _system.TryComp<PlantSelectorStateComponent>(_owner, out var current) &&
            ReferenceEquals(current, _state) && current.RoundSeed == _round &&
            current.SpeciesId == _species && ReferenceEquals(current.OwnedNodes, _original) &&
            current.OwnedNodes.SetEquals(_values) && current.HarvestSingleOverride == _harvestOverride &&
            current.HarvestModeOverride == _harvestMode;

        public bool TryApply()
        {
            if (!IsCurrent())
                return false;

            // Component is server-owned and non-networked. Pure field assignments;
            // no Dirty, AddComp, RemoveComp, transform or gameplay callbacks.
            _state.RoundSeed = _nextRound;
            _state.SpeciesId = _nextSpecies;
            _state.OwnedNodes = _next;
            _state.HarvestSingleOverride = _nextHarvestOverride;
            _state.HarvestModeOverride = _nextHarvestMode;
            _applied = true;
            return true;
        }

        public void Seal() => _sealed = true;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_sealed)
                return;

            if (_applied)
            {
                _state.RoundSeed = _round;
                _state.SpeciesId = _species;
                _state.OwnedNodes = _original;
                _state.HarvestSingleOverride = _harvestOverride;
                _state.HarvestModeOverride = _harvestMode;
            }

            if (_created)
                _system._cleanup.Add(new Cleanup(_owner, _state, _round, _species, _original, _values, _harvestOverride, _harvestMode));
        }
    }
}
