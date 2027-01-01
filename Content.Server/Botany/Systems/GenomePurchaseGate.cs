using System.Collections.Frozen;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Components;

namespace Content.Server.Botany.Systems;

public enum SelectorPrepareError
{
    None, InvalidSpecimen, UnknownSpecies, InvalidProgress, InvalidRequest,
    StaleRound, StaleSpecies, StaleRevision, PaymentUnavailable, QuoteRejected, InvalidTransition
}

/// <summary>Opaque revision is a freshness check, NOT an authorization token.</summary>
public sealed record SelectorPurchaseIdentity(string RoundSeed, string SpeciesId, string Revision);

/// <summary>Null PathTarget confirms the ordered plan; non-null confirms only its shortest path to the target.</summary>
public sealed record SelectorPurchaseRequest(
    SelectorPurchaseIdentity Expected, IReadOnlyList<string> OrderedPlan, string? PathTarget);

public sealed class SelectorPurchaseView
{
    internal SelectorPurchaseView(GenomeMap map, int specimenUid, int? geneticsUid, FrozenSet<string> owned,
        SelectorPurchaseIdentity identity, HarvestType? harvestMode)
    {
        Map = map;
        HarvestModeOverride = harvestMode;
        HarvestSingleOverride = SelectorHarvestOrder.LegacyBit(harvestMode);
        SpecimenUid = specimenUid;
        GeneticsUid = geneticsUid;
        Owned = owned;
        Identity = identity;
    }

    public GenomeMap Map { get; }
    public int SpecimenUid { get; }
    public int? GeneticsUid { get; }
    public IReadOnlySet<string> Owned { get; }
    public SelectorPurchaseIdentity Identity { get; }
    public bool? HarvestSingleOverride { get; }
    public HarvestType? HarvestModeOverride { get; }
}

/// <summary>Refreshed server proposal. Ready means the preconditions passed, not that any payment or purchase occurred.</summary>
public sealed record SelectorPurchasePreparation(SelectorPrepareError Error, PurchaseQuote? Quote)
{
    public bool Ready => Error == SelectorPrepareError.None && Quote is { Accepted: true };
}

/// <summary>Pure shared-with-tests validation. No state or reagent side effects.</summary>
public static class GenomePurchaseGate
{
    public static SelectorPurchaseView? TryCreateView(GenomeMap map, int specimenUid, int? geneticsUid,
        string? storedRound, string? storedSpecies, IReadOnlySet<string>? storedOwned, bool? storedHarvestOverride = null, HarvestType? storedHarvestMode = null)
    {
        var sameMap = storedRound == map.RoundSeed && storedSpecies == map.SpeciesId;
        if (sameMap && (storedOwned == null || storedOwned.Count > map.Nodes.Count ||
                        storedOwned.Any(string.IsNullOrEmpty)))
            return null;

        var owned = sameMap
            ? storedOwned!.ToFrozenSet(StringComparer.Ordinal)
            : new[] { "root" }.ToFrozenSet(StringComparer.Ordinal);

        // Empty-plan validation still checks root, known IDs, transitions and connectivity.
        if (GenomePurchase.QuotePlan(map, owned, [], BigInteger.Zero).Error != PurchaseError.Empty)
            return null;

        var harvestMode = SelectorHarvestOrder.ResolveMode(map, owned, sameMap ? storedHarvestMode : null,
            sameMap ? storedHarvestOverride : null);
        var identity = new SelectorPurchaseIdentity(map.RoundSeed, map.SpeciesId,
            Revision(map, specimenUid, geneticsUid, owned, harvestMode));
        return new(map, specimenUid, geneticsUid, owned, identity, harvestMode);
    }

    public static SelectorPrepareError ValidateRequest(SelectorPurchaseView view, SelectorPurchaseRequest? request)
    {
        if (request?.Expected == null || request.OrderedPlan == null ||
            request.OrderedPlan.Count == 0 || request.OrderedPlan.Count > view.Map.Nodes.Count)
            return SelectorPrepareError.InvalidRequest;
        if (request.Expected.RoundSeed != view.Identity.RoundSeed)
            return SelectorPrepareError.StaleRound;
        if (request.Expected.SpeciesId != view.Identity.SpeciesId)
            return SelectorPrepareError.StaleSpecies;
        if (request.Expected.Revision != view.Identity.Revision)
            return SelectorPrepareError.StaleRevision;
        return SelectorPrepareError.None;
    }

    public static SelectorPurchasePreparation Prepare(SelectorPurchaseView view,
        SelectorPurchaseRequest request, BigInteger available) => PrepareCore(view, request, available);

    /// <summary>Read-only requirements, independent of payment availability.</summary>
    public static SelectorPurchasePreparation PrepareRequirements(SelectorPurchaseView view,
        SelectorPurchaseRequest request) => PrepareCore(view, request, null);

    private static SelectorPurchasePreparation PrepareCore(SelectorPurchaseView view,
        SelectorPurchaseRequest request, BigInteger? available)
    {
        var error = ValidateRequest(view, request);
        if (error != SelectorPrepareError.None)
            return new(error, null);

        var plan = request.OrderedPlan.ToArray();
        if (plan.Length == 0 || plan.Length > view.Map.Nodes.Count)
            return new(SelectorPrepareError.InvalidRequest, null);

        PurchaseQuote quote;
        if (request.PathTarget is { } pathTarget)
        {
            // The client chooses a route, not a price or a grant. Recompute it
            // only inside that request, using the authoritative map and real owned
            // nodes. Missing connectors must fail rather than be silently purchased.
            if (!plan.Contains(pathTarget, StringComparer.Ordinal))
                return new(SelectorPrepareError.InvalidRequest, null);
            quote = available is { } pathFunds
                ? GenomePurchase.QuotePath(view.Map, view.Owned, plan, pathTarget, pathFunds)
                : GenomePurchase.QuotePathRequirements(view.Map, view.Owned, plan, pathTarget);
        }
        else
        {
            quote = available is { } planFunds
                ? GenomePurchase.QuotePlan(view.Map, view.Owned, plan, planFunds)
                : GenomePurchase.QuotePlanRequirements(view.Map, view.Owned, plan);
        }
        return new(quote.Accepted ? SelectorPrepareError.None : SelectorPrepareError.QuoteRejected, quote);
    }

    private static string Revision(GenomeMap map, int specimenUid, int? geneticsUid,
        IReadOnlySet<string> owned, HarvestType? harvestMode)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(map.RoundSeed);
            writer.Write(map.SpeciesId);
            writer.Write(specimenUid);
            writer.Write(geneticsUid.HasValue);
            if (geneticsUid.HasValue)
                writer.Write(geneticsUid.Value);
            writer.Write(harvestMode.HasValue);
            if (harvestMode.HasValue)
                writer.Write((byte)harvestMode.Value);
            writer.Write(owned.Count);
            foreach (var id in owned.Order(StringComparer.Ordinal))
                writer.Write(id);
        }

        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }
}
