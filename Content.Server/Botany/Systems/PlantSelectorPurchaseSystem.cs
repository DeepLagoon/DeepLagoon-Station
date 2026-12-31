using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

/// <summary>
/// Read-side port for the future actual reagent source. The implementation must resolve a real
/// server-owned balance, return whole spendable mutagen units, not change world state, and
/// fail if the source cannot be used. No implementation or payment method is supplied here.
/// </summary>
public interface ISelectorPurchasePayment
{
    bool TryGetAvailable(EntityUid paymentSource, out BigInteger available);
}

/// <summary>
/// Read-only authoritative purchase preparation. Only a server BUI handler which has already
/// checked actor, open session, access/reach, and bound device/specimen may call it.
/// Does not subscribe to network events, spend reagent, bind state, or apply transitions.
/// </summary>
public sealed partial class PlantSelectorPurchaseSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private PlantSelectorMapSystem _map = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantSystem _plant = default!;

    /// <summary>
    /// Accepts the actual seed packet or living tray plant, not raw snapshot IDs, pollen or prototypes.
    /// Fresh packets without an editable snapshot are read from their species; reading must not allocate
    /// snapshots or write selector state. The visible specimen's current UID is part of the revision.
    /// </summary>
    public bool TryReadView(EntityUid specimen, [NotNullWhen(true)] out SelectorPurchaseView? view,
        out SelectorPrepareError error)
    {
        view = null;
        error = SelectorPrepareError.InvalidSpecimen;
        if (!_net.IsServer || !IsLiveEntity(specimen))
            return false;

        EntityUid? genetics;
        string species;
        if (TryComp<SeedComponent>(specimen, out var seed))
        {
            species = seed.PlantProtoId.Id;
            genetics = seed.PlantData;
            if (genetics is { } snapshot && (!IsLiveEntity(snapshot) ||
                Transform(snapshot).ParentUid != specimen || MetaData(snapshot).EntityPrototype != null ||
                !HasComp<PlantComponent>(snapshot)))
                return false;
            if (!_botany.TryGetPlantComponent<PlantComponent>(genetics, seed.PlantProtoId, out _) ||
                !_botany.TryGetPlantComponent<PlantDataComponent>(genetics, seed.PlantProtoId, out _))
                return false;
        }
        else
        {
            if (!TryComp<PlantHolderComponent>(specimen, out var holder) || holder.Dead || !(holder.Health > 0) ||
                !HasComp<PlantComponent>(specimen) || !HasComp<PlantDataComponent>(specimen) ||
                !_plant.TryGetTray(specimen, out var tray) || !IsLiveEntity(tray.Owner) ||
                tray.Comp.PlantEntity != specimen || MetaData(specimen).EntityPrototype is not { } prototype)
                return false;
            species = prototype.ID;
            genetics = specimen;
        }

        if (string.IsNullOrEmpty(species) || !_map.TryGetMap(species, out var authoritativeMap))
        {
            error = SelectorPrepareError.UnknownSpecies;
            return false;
        }

        PlantSelectorStateComponent? state = null;
        if (genetics is { } owner)
            TryComp(owner, out state);

        view = GenomePurchaseGate.TryCreateView(authoritativeMap, specimen.Id, genetics?.Id,
            state?.RoundSeed, state?.SpeciesId, state?.OwnedNodes, state?.HarvestSingleOverride, state?.HarvestModeOverride);
        error = view == null ? SelectorPrepareError.InvalidProgress : SelectorPrepareError.None;
        return view != null;
    }

    /// <summary>
    /// Recompute even if the client already has a quote. Ready is advisory; the real commit path
    /// must revalidate here and atomically commit the full reagent debit + all selected nodes or
    /// species replacement. A species transition never awards the old plan's preceding nodes.
    /// This method intentionally provides no state-writing path while that transaction is missing.
    /// </summary>
    public SelectorPurchasePreparation PrepareCommit(EntityUid specimen, EntityUid paymentSource,
        SelectorPurchaseRequest request, ISelectorPurchasePayment payment)
    {
        if (!TryReadView(specimen, out var view, out var error))
            return new(error, null);
        error = GenomePurchaseGate.ValidateRequest(view, request);
        if (error != SelectorPrepareError.None)
            return new(error, null);

        if (!IsLiveEntity(paymentSource) || payment == null ||
            !payment.TryGetAvailable(paymentSource, out var available) || !IsLiveEntity(paymentSource))
            return new(SelectorPrepareError.PaymentUnavailable, null);

        // No cached view may authorize a purchase: re-resolve the actual sample after reading the balance.
        if (!TryReadView(specimen, out view, out error))
            return new(error, null);

        var result = GenomePurchaseGate.Prepare(view, request, available);
        if (result.Ready && result.Quote?.TargetSpeciesId is { } target && !TransitionStillValid(view, target))
            return new(SelectorPrepareError.InvalidTransition, null);
        return result;
    }

    /// <summary>
    /// Revalidate a held physical escrow against the current map and real specimen.
    /// The reserved funds are no longer part of available balance. Still validate
    /// the exact target species against current prototypes/rules; never assume a cached quote.
    /// </summary>
    internal SelectorPurchasePreparation PrepareReservedRequirements(EntityUid specimen, SelectorPurchaseRequest request)
    {
        if (!TryReadView(specimen, out var view, out var error))
            return new(error, null);
        var result = GenomePurchaseGate.PrepareRequirements(view, request);
        if (result.Ready && result.Quote?.TargetSpeciesId is { } target && !TransitionStillValid(view, target))
            return new(SelectorPrepareError.InvalidTransition, null);
        return result;
    }

    private bool TransitionStillValid(SelectorPurchaseView view, string target)
    {
        var genetics = view.GeneticsUid is { } uid ? new EntityUid(uid) : (EntityUid?) null;
        var sourceProto = new EntProtoId(view.Map.SpeciesId);
        var targetProto = new EntProtoId(target);
        return target != view.Map.SpeciesId &&
            _botany.TryGetPlantComponent<PlantDataComponent>(genetics, sourceProto, out var sourceData) &&
            sourceData.MutationPrototypes.Contains(targetProto) &&
            _botany.TryGetPlantComponent<PlantDataComponent>(null, targetProto, out _) &&
            _botany.TryGetPlantComponent<PlantComponent>(null, targetProto, out _);
    }

    private bool IsLiveEntity(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);
}
