using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.GameTicking;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

public enum SelectorSpeciesPreflightError
{
    None, InvalidSpecimen, StaleView, InvalidTarget, LiveTrayUnsupported
}

/// <summary>Trusted game-thread stager. The purchase coordinator exclusively owns payment,
/// session and quote validation. Both packet genetics and living tray pointers use reversible CAS.</summary>
public sealed partial class PlantSelectorTransitionSystem : EntitySystem,
    ISelectorTransitionStager, ISelectorFreshSeedStager
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private PlantSelectorMapSystem _map = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantChemicalsSystem _speciesChemistry = default!;
    [Dependency] private PlantMutationSystem _ordinaryMutation = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private SelectorSeedFieldsSystem _fields = default!;

    private sealed record Work(EntityUid Packet, SeedComponent Component, SelectorSeedStageLease Lease, string? Name, string? Description)
    {
        public bool Published;
        public bool RollbackReported;
        public bool PublicationReported;
    }

    private readonly List<Work> _work = new();
    private readonly List<(EntityUid Packet, EntityUid Snapshot)> _abandoned = new();
    private readonly HashSet<EntityUid> _cleanupReported = new();
    private bool _draining;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Drain());
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        Drain();
    }

    /// <summary>Read-only preflight for a server-authenticated view and one direct species edge.
    /// The actual living plant or seed is revalidated by its authoritative server identity.</summary>
    public SelectorSpeciesPreflightError Preflight(SelectorPurchaseView view, string targetSpeciesId)
    {
        if (!TryResolve(view, out var packet, out _, out var genetics, out var isSeed))
            return SelectorSpeciesPreflightError.StaleView;

        if (targetSpeciesId == view.Map.SpeciesId ||
            !_map.TryGetMap(view.Map.SpeciesId, out var currentMap) || currentMap.RoundSeed != view.Map.RoundSeed ||
            !currentMap.Nodes.Any(n => n.Kind == NodeKind.Transition && n.TargetSpeciesId == targetSpeciesId) ||
            !_botany.TryGetPlantComponent<PlantDataComponent>(genetics, new EntProtoId(view.Map.SpeciesId), out var data) ||
            !data.MutationPrototypes.Contains(new EntProtoId(targetSpeciesId)) ||
            !TryTemplate(targetSpeciesId, out _, out _) ||
            !_map.TryGetMap(targetSpeciesId, out var targetMap) || targetMap.RoundSeed != view.Map.RoundSeed)
            return SelectorSpeciesPreflightError.InvalidTarget;

        return IsLive(packet) ? SelectorSpeciesPreflightError.None : SelectorSpeciesPreflightError.StaleView;
    }

    bool ISelectorTransitionStager.TryStage(SelectorPurchaseView view, string targetSpeciesId,
        out ISelectorStagedMutation? staged)
    {
        staged = null;
        if (Preflight(view, targetSpeciesId) != SelectorSpeciesPreflightError.None)
            return false;
        return TryComp<SeedComponent>(new EntityUid(view.SpecimenUid), out _)
            ? TryStagePacket(view, targetSpeciesId, transition: true, out _, out staged)
            : TryStageTray(view, targetSpeciesId, out staged);
    }

    public bool CanStageTransition(SelectorPurchaseView view, string targetSpeciesId) =>
        Preflight(view, targetSpeciesId) == SelectorSpeciesPreflightError.None;

    bool ISelectorFreshSeedStager.TryStageFreshSeedSnapshot(SelectorPurchaseView view,
        out EntityUid candidate, out ISelectorStagedMutation? staged) =>
        TryStageFreshSeedSnapshot(view, out candidate, out staged);

    internal bool TryStageFreshSeedSnapshot(SelectorPurchaseView view, out EntityUid candidate,
        out ISelectorStagedMutation? staged)
    {
        candidate = EntityUid.Invalid;
        staged = null;
        if (view.GeneticsUid != null)
            return false;
        return TryStagePacket(view, view.Map.SpeciesId, transition: false, out candidate, out staged);
    }

    private bool TryStagePacket(SelectorPurchaseView view, string targetSpeciesId, bool transition,
        out EntityUid candidate, out ISelectorStagedMutation? staged)
    {
        candidate = EntityUid.Invalid;
        staged = null;
        if (!TryResolve(view, out var packet, out var seed, out var sourceGenetics, out var isSeed) ||
            !isSeed || seed is null ||
            !TryTemplate(targetSpeciesId, out var prototype, out var targetData) ||
            transition && Preflight(view, targetSpeciesId) != SelectorSpeciesPreflightError.None ||
            !transition && seed.PlantData != null)
            return false;

        var before = SelectorSeedFieldState.Read(seed);
        try
        {
            // Stage only a detached child. Initialize the destination genotype,
            // then project ordinary acquired genes before checking the lease.
            var newSnapshot = EntityManager.CreateEntityUninitialized(null);
            _abandoned.Add((packet, newSnapshot));
            foreach (var entry in prototype.Components.Values)
            {
                var component = entry.Component;
                if (!IsGenotypeComponent(component))
                    continue;
                var copy = (Component)_serialization.CreateCopy(component, notNullableOverride: true);
                AddComp(newSnapshot, copy);
            }
            EntityManager.InitializeAndStartEntity(newSnapshot, doMapInit: false);
            if (transition)
                _ordinaryMutation.ApplySpeciesTransitionGenetics(sourceGenetics, new EntProtoId(view.Map.SpeciesId),
                    newSnapshot, new EntProtoId(targetSpeciesId));
            else
                _speciesChemistry.EnsureSpeciesVariant(newSnapshot, new EntProtoId(targetSpeciesId));
            _transform.SetParent(newSnapshot, packet);
            if (!IsOwnedSnapshot(packet, newSnapshot) || !TryResolve(view, out var actualPacket,
                    out var actualSeed, out _, out var actualIsSeed) || !actualIsSeed || actualPacket != packet ||
                !ReferenceEquals(actualSeed, seed) || SelectorSeedFieldState.Read(seed) != before ||
                transition && Preflight(view, targetSpeciesId) != SelectorSpeciesPreflightError.None)
                return false;

            var after = new SelectorSeedFieldState(new EntProtoId(targetSpeciesId), newSnapshot,
                transition ? null : before.HealthOverride);
            // Stage object is registered BEFORE the payment gate. Seal/Dispose cannot allocate
            // or request engine changes; next update owns deferred replication and garbage cleanup.
            bool Current() => IsOwnedSnapshot(packet, newSnapshot) &&
                TryResolve(view, out var now, out var current, out _, out var currentSeed) &&
                currentSeed && now == packet && ReferenceEquals(current, seed) &&
                SelectorSeedFieldState.Read(seed) == before &&
                (!transition || !HasComp<PlantSelectorStateComponent>(newSnapshot) &&
                    Preflight(view, targetSpeciesId) == SelectorSpeciesPreflightError.None);
            var lease = new SelectorSeedStageLease(before, after, Current,
                (a,b) => _fields.TryCompareExchange(packet,seed,a,b));
            var name = transition ? Loc.GetString("botany-seed-packet-name",
                ("seedName", Loc.GetString(targetData.Name)), ("seedNoun", Loc.GetString(targetData.Noun))) : null;
            var description = transition ? ProtoMan.Index<EntityPrototype>(targetData.PacketPrototype.Id).Description : null;
            _work.Add(new(packet, seed, lease, name, description));
            _abandoned.Remove((packet, newSnapshot));
            candidate = newSnapshot;
            staged = lease;
            return true;
        }
        catch (Exception ex)
        {
            // Staging is before escrow and never changes the original fields. Known candidates
            // remain tracked for safe cleanup even if start/parent callbacks throw.
            Log.Error($"Selector snapshot staging failed for {packet}: {ex}");
            return false;
        }
    }

    private static bool IsGenotypeComponent(IComponent component) =>
        component.GetType().Namespace?.StartsWith("Content.Shared.Botany", StringComparison.Ordinal) == true &&
        component is not (PlantDataComponent or PlantHolderComponent or PlantSelectorStateComponent or
            PlantSelectorGrowthProjectionComponent or SeedComponent or ProduceComponent or BotanySwabComponent);

    private bool TryTemplate(string species, out EntityPrototype prototype, out PlantDataComponent data)
    {
        prototype = default!;
        data = default!;
        if (string.IsNullOrEmpty(species) || !ProtoMan.TryIndex<EntityPrototype>(species, out var proto) ||
            proto.Abstract || !proto.TryComp<PlantComponent>(out _, Factory) ||
            !proto.TryComp<PlantHolderComponent>(out _, Factory) ||
            !proto.TryComp<PlantDataComponent>(out var plantData, Factory) ||
            !ProtoMan.TryIndex<EntityPrototype>(plantData.PacketPrototype.Id, out var packet) ||
            packet.Abstract || !packet.TryComp<SeedComponent>(out var seed, Factory) || seed.PlantProtoId.Id != species)
            return false;
        prototype = proto; data = plantData; return true;
    }

    private bool TryResolve(SelectorPurchaseView view, out EntityUid specimen, out SeedComponent? seed,
        out EntityUid? genetics, out bool isSeed)
    {
        specimen = new EntityUid(view.SpecimenUid);
        seed = null; genetics = null; isSeed = false;
        if (!_net.IsServer || !IsLive(specimen) || !_map.TryGetMap(view.Map.SpeciesId, out var map) ||
            map.RoundSeed != view.Map.RoundSeed)
            return false;

        if (TryComp<SeedComponent>(specimen, out var seedComp))
        {
            isSeed = true; seed = seedComp;
            if (seedComp.PlantProtoId.Id != view.Map.SpeciesId)
                return false;
            genetics = seedComp.PlantData;
            if (genetics is { } snapshot && !IsOwnedSnapshot(specimen, snapshot))
                return false;
        }
        else
        {
            if (!TryComp<PlantHolderComponent>(specimen, out var holder) || holder.Dead || holder.Health <= 0 ||
                !HasComp<PlantComponent>(specimen) || MetaData(specimen).EntityPrototype?.ID != view.Map.SpeciesId ||
                !_plant.TryGetTray(specimen, out var tray) || !IsLive(tray.Owner) || tray.Comp.PlantEntity != specimen)
                return false;
            genetics = specimen;
        }
        if (genetics?.Id != view.GeneticsUid)
            return false;

        PlantSelectorStateComponent? state = null;
        if (genetics is { } owner)
            TryComp(owner, out state);
        // Reuse canonical purchase gate's revision/owned-map validation; never a parallel quote.
        var current = GenomePurchaseGate.TryCreateView(map, specimen.Id, genetics?.Id,
            state?.RoundSeed, state?.SpeciesId, state?.OwnedNodes, state?.HarvestSingleOverride, state?.HarvestModeOverride);
        return current != null && current.Identity == view.Identity;
    }

    private bool IsLive(EntityUid uid) => uid.Valid && !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);
    private bool IsOwnedSnapshot(EntityUid owner, EntityUid snapshot) =>
        IsLive(owner) && IsLive(snapshot) && Transform(snapshot).ParentUid == owner &&
        MetaData(snapshot).EntityPrototype == null && HasComp<PlantComponent>(snapshot);

    // Immediate post-transaction publication; unfinished reentrant stages are not expired.
    internal void PublishCompleted() => Drain(expireUnfinished: false);

    private void Drain(bool expireUnfinished = true)
    {
        if (!_net.IsServer || _draining)
            return;
        _draining = true;
        try
        {
            // Leases must be used synchronously on the game thread. Expire unfinished ones
            // at the next system update/round cleanup instead of leaking hidden candidates.
            for (var i = _work.Count - 1; i >= 0; i--)
            {
                var work = _work[i];
                var lease = work.Lease;
                if (!lease.Sealed && !lease.Disposed)
                {
                    if (!expireUnfinished)
                        continue;
                    lease.Dispose();
                }
                if (lease.RollbackFailed && !work.RollbackReported)
                {
                    work.RollbackReported = true;
                    Log.Error($"Selector seed rollback encountered an externally changed packet {work.Packet}; current fields were preserved.");
                }

                var published = TryPublish(work);
                var clean = lease.Sealed
                    ? CleanupSnapshot(work.Packet, lease.Before.Genetics)
                    : CleanupSnapshot(work.Packet, lease.After.Genetics);
                if (lease.RollbackFailed)
                    clean = CleanupSnapshot(work.Packet, lease.Before.Genetics) && clean;
                if (published && clean)
                    _work.RemoveAt(i);
            }
            DrainTrayWork(expireUnfinished);
            if (!expireUnfinished)
                return;
            for (var i = _abandoned.Count - 1; i >= 0; i--)
            {
                var entry = _abandoned[i];
                if (CleanupSnapshot(entry.Packet, entry.Snapshot))
                    _abandoned.RemoveAt(i);
            }
        }
        finally { _draining = false; }
    }

    private bool TryPublish(Work work)
    {
        var lease = work.Lease;
        if (work.Published || !lease.Sealed)
            return true;
        if (!IsLive(work.Packet) || !TryComp<SeedComponent>(work.Packet, out var seed) ||
            !ReferenceEquals(seed, work.Component) || SelectorSeedFieldState.Read(seed) != lease.After)
            return work.Published = true; // Deleted or already superseded by a later committed stage.
        try
        {
            _fields.Publish(work.Packet, work.Component, lease.After);
            if (work.Name != null && IsLive(work.Packet) && SelectorSeedFieldState.Read(seed) == lease.After)
                _meta.SetEntityName(work.Packet, work.Name, raiseEvents: false);
            if (work.Description != null && IsLive(work.Packet) && SelectorSeedFieldState.Read(seed) == lease.After)
                _meta.SetEntityDescription(work.Packet, work.Description);
            return work.Published = true;
        }
        catch (Exception ex)
        {
            // Dirty can invoke arbitrary game callbacks. Payment is already sealed; retry the
            // publication next update, but do not attempt to replay/debit/revert the swap.
            if (!work.PublicationReported)
            {
                work.PublicationReported = true;
                Log.Error($"Selector seed publication will retry for {work.Packet}: {ex}");
            }
            return false;
        }
    }

    private bool CleanupSnapshot(EntityUid packet, EntityUid? snapshot)
    {
        if (snapshot is not { } uid)
            return true;
        if (!IsLive(uid))
        {
            _cleanupReported.Remove(uid);
            return true;
        }
        if (IsLive(packet) && TryComp<SeedComponent>(packet, out var seed) && seed.PlantData == uid)
            return true; // Never delete currently active genetics, even after an illegal external change.
        if (MetaData(uid).EntityPrototype != null)
            return true;
        var parent = Transform(uid).ParentUid;
        if (parent.Valid && parent != packet)
            return true; // A legitimate independent owner now holds this snapshot; leave it alone.
        try
        {
            QueueDel(uid);
            _cleanupReported.Remove(uid);
            return true;
        }
        catch (Exception ex)
        {
            if (_cleanupReported.Add(uid))
                Log.Error($"Selector snapshot cleanup will retry for {uid}: {ex}");
            // QueueDeleteEntity marks queued before invoking callbacks. If the callback itself
            // threw, deletion is already scheduled; otherwise retain the tracked cleanup task.
            return !IsLive(uid);
        }
    }
}
