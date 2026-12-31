using System.Collections.Immutable;
using System.Collections.Generic;
using System;
using System.Linq;
using System.Globalization;
using System.Numerics;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Components;
using Content.Shared.Botany;
using Content.Shared.Botany.Selector.Map;

namespace Content.Client.Botany.UI;

/// <summary>Client-only, authoritative read model. Wire conversion belongs to the BUI boundary.</summary>
public sealed record SelectorWindowSnapshot(
    string SessionId, string SampleId, string Revision, long StateVersion, GenomeMap Map, string SpecimenName, GameGenomeBaseline Baseline,
    GamePlantStats CurrentStats, decimal? CurrentFoodTotal, decimal? CurrentOtherTotal, int? PriorHarvests,
    IReadOnlyCollection<string> Owned, BigInteger? MutagenBalance, bool CanPurchase,
    IReadOnlyDictionary<string, SelectorNodeText>? LocalizedNodes = null, BigInteger? ExactMutagenCents = null, bool CurrentChemistryAllocationUnavailable = false,
    bool? HarvestSingleOverride = null, HarvestType? HarvestModeOverride = null,
    float? ReadyToxinLevel = null, IReadOnlyList<SelectorUniquePriceWire>? UniquePrices = null);

public sealed record SelectorNodeText(string Name, string Description)
{
    public static SelectorNodeText FromWire(SelectorNodeWire node) => new(
        node.Kind == SelectorWireKind.Root ? Loc.GetString("plant-selector-window-root")
            : node.NameIsLocId ? Loc.GetString(node.Name) : node.Name,
        node.Kind switch
        {
            SelectorWireKind.Root => Loc.GetString("plant-selector-window-root-desc"),
            SelectorWireKind.Transition => Loc.GetString("plant-selector-window-transition-desc"),
            _ => node.DescriptionIsLocId ? Loc.GetString(node.Description) : node.Description,
        });
}
public enum SelectorConfirmMode { Plan, Path }
public sealed record SelectorQuoteRequest(
    long RequestId, string SessionId, string SampleId, string Revision, string RoundSeed, string SpeciesId,
    SelectorConfirmMode Mode, string? PathTarget, IReadOnlyList<string> OrderedPlan, IReadOnlyList<string> ExpectedOrderedPath, BigInteger ExpectedCost, long StateVersion = 0, bool ExecuteImmediately = false);
public sealed record SelectorQuoteResponse(
    long RequestId, string SessionId, string SampleId, string Revision, string RoundSeed, string SpeciesId,
    bool Accepted, string? QuoteHandle, IReadOnlyList<string> OrderedNodes, BigInteger Cost, string? Message = null);
public sealed record SelectorPurchaseRequest(SelectorQuoteRequest Quote, string? QuoteHandle);

public enum SelectorRequestState { Idle, Quoting, Purchasing, Rejected, ChangedQuote, InsufficientFunds, TimedOut }

/// <summary>Owns only the draft; observations and acquired nodes can change only through SetSnapshot.</summary>
public sealed class SelectorWindowModel
{
    private readonly HashSet<string> _owned = new(StringComparer.Ordinal);
    private string[] _plan = [];
    private long _sequence;
    private int _epoch;
    private float _requestAge;
    private const float RequestTimeoutSeconds = 5f;
    private SelectorQuoteRequest? _pending;
    private SelectorQuoteRequest? _inFlight;

    public SelectorWindowSnapshot? Snapshot { get; private set; }
    public IReadOnlyCollection<string> Owned => ImmutableArray.CreateRange(_owned);
    public IReadOnlyList<string> Plan => ImmutableArray.CreateRange(_plan);
    public SelectorRequestState RequestState { get; private set; }
    public string? ServerMessage { get; private set; }
    public BigInteger? RevisedPrice { get; private set; }
    public int SnapshotEpoch { get; private set; }
    public bool Locked => _inFlight != null;

    public event Action? Changed;

    public bool SetSnapshot(SelectorWindowSnapshot data)
    {
        if (data.Baseline.SpeciesId != data.Map.SpeciesId || data.MutagenBalance < 0 || data.ExactMutagenCents < 0 ||
            data.ExactMutagenCents is { } exact && (data.MutagenBalance is not { } whole || exact / 100 != whole) ||
            string.IsNullOrEmpty(data.SessionId) || string.IsNullOrEmpty(data.SampleId) || string.IsNullOrEmpty(data.Revision) || data.StateVersion < 0 || data.PriorHarvests < 0)
            throw new ArgumentException("Invalid selector snapshot.", nameof(data));

        var old = Snapshot;
        if (old != null && old.SessionId == data.SessionId && data.StateVersion < old.StateVersion)
            return false; // ignore late snapshots in this bound session, even after mutation
        var switched = old == null || old.SessionId != data.SessionId || old.SampleId != data.SampleId
            || old.Map.RoundSeed != data.Map.RoundSeed || old.Map.SpeciesId != data.Map.SpeciesId
            || !old.Map.Nodes.SequenceEqual(data.Map.Nodes) || !old.Map.Edges.SequenceEqual(data.Map.Edges);
        var owned = data.Owned.ToHashSet(StringComparer.Ordinal);
        // Verify authoritative progress using the very same graph validator used by purchases.
        var validation = GenomePurchase.QuotePlan(data.Map, owned, [], BigInteger.Zero);
        if (validation.Error != PurchaseError.Empty)
            throw new ArgumentException("Invalid acquired-node snapshot.", nameof(data));

        var baseline = data.Baseline with
        {
            Recipe = data.Baseline.Recipe == null ? null : ImmutableArray.CreateRange(data.Baseline.Recipe)
        };
        Snapshot = data with
        {
            Baseline = baseline,
            Owned = ImmutableArray.CreateRange(owned),
            LocalizedNodes = data.LocalizedNodes?.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            UniquePrices = data.UniquePrices == null ? null : ImmutableArray.CreateRange(data.UniquePrices)
        };
        var previousPlan = _plan;
        var contextChanged = switched || old!.StateVersion != data.StateVersion || old.Revision != data.Revision || !_owned.SetEquals(owned)
            || old.MutagenBalance != data.MutagenBalance || old.CanPurchase != data.CanPurchase
            || old.PriorHarvests != data.PriorHarvests;
        _owned.Clear();
        _owned.UnionWith(owned);
        _plan = switched ? [] : GenomePurchase.RebuildPlan(data.Map, _owned, _plan).ToArray();
        contextChanged |= !previousPlan.SequenceEqual(_plan, StringComparer.Ordinal);
        // An authoritative stock/harvest update is NOT a different map or user gesture.
        // A pending click can still be resolved against the newest snapshot, but never
        // reuse a stale network quote. An in-flight debit stays locked until a result,
        // committed revision, different sample, or bounded missing-response timeout.
        if (switched)
            unchecked { SnapshotEpoch++; _epoch++; }
        if (switched || _inFlight != null && data.Revision != _inFlight.Revision)
            _inFlight = null;
        if (contextChanged)
        {
            _pending = null;
            if (!Locked)
                _requestAge = 0;
            RevisedPrice = null;
            ServerMessage = null;
            RequestState = Locked ? SelectorRequestState.Purchasing : SelectorRequestState.Idle;
        }
        Changed?.Invoke();
        return switched;
    }

    /// <summary>Format actual arbitrary-length cents without converting through decimal,
    /// float, or a single FixedPoint2 vessel. The price budget remains whole units.</summary>
    public static string FormatStoredMutagen(BigInteger cents, CultureInfo culture)
    {
        if (cents < 0)
            throw new ArgumentOutOfRangeException(nameof(cents));
        var units = BigInteger.DivRem(cents, 100, out var fractional);
        return units.ToString("N0", culture) + culture.NumberFormat.NumberDecimalSeparator +
            fractional.ToString("D2", CultureInfo.InvariantCulture);
    }

    private bool Editable => Snapshot != null && !Locked;

    private void DraftChanged()
    {
        _pending = null;
        _requestAge = 0;
        RevisedPrice = null;
        ServerMessage = null;
        RequestState = SelectorRequestState.Idle;
        unchecked { _epoch++; }
        Changed?.Invoke();
    }

    /// <summary>Immediate local single-click. A same-node second click reverses the provisional
    /// edit (addition or removal) before sending the independent shortest-path purchase.</summary>
    public Action? Toggle(string id, bool wasPlanned)
    {
        var s = Snapshot;
        if (!Editable || s == null || _owned.Contains(id) || !s.Map.NodesById.TryGetValue(id, out var node) || node.Kind == NodeKind.Unique)
            return null;
        if (wasPlanned != _plan.Contains(id, StringComparer.Ordinal))
            return null;
        var previous = _plan.ToArray();
        if (wasPlanned)
        {
            _plan = GenomePurchase.RebuildPlan(s.Map, _owned, _plan.Where(n => n != id)).ToArray();
            DraftChanged();
            return RestoreToggle(previous);
        }

        var quote = DraftExtension(s, id);
        if (quote is not { Accepted: true })
            return null;
        var path = quote.Steps.Select(step => step.NodeId);
        _plan = _plan.Concat(path).ToArray();
        DraftChanged();
        return RestoreToggle(previous);
    }

    private Action RestoreToggle(string[] previous)
    {
        var epoch = _epoch;
        return () =>
        {
            if (!Editable || Snapshot is not { } current || epoch != _epoch)
                return;
            // Rebase if ownership was updated meanwhile. Do not resurrect learned nodes.
            _plan = GenomePurchase.RebuildPlan(current.Map, _owned, previous).ToArray();
            DraftChanged();
        };
    }

    public void Rollback()
    {
        if (!Editable)
            return;
        _plan = [];
        DraftChanged();
    }

    public PurchaseQuote? PlanQuote() => Snapshot is { } s
        ? s.MutagenBalance is { } balance
            ? GenomePurchase.QuotePlan(s.Map, _owned, _plan, balance)
            : GenomePurchase.QuotePlanRequirements(s.Map, _owned, _plan)
        : null;

    // Extending a draft treats the visible planned nodes as possible anchors. Its
    // cost is not the price of a purchase; quote the actual paid path separately.
    private PurchaseQuote? DraftExtension(SelectorWindowSnapshot s, string id)
    {
        if (_plan.Any(p => s.Map.Nodes.Any(n => n.Id == p && n.Kind == NodeKind.Transition)))
            return null;
        var anchors = _owned.Concat(_plan).ToHashSet(StringComparer.Ordinal);
        return GenomePurchase.QuotePathRequirements(s.Map, anchors, s.Map.Nodes.Select(n => n.Id), id);
    }

    public PurchaseQuote? PathQuote(string id)
    {
        if (Snapshot is not { } s)
            return null;
        IEnumerable<string> shown = _plan;
        if (!_plan.Contains(id, StringComparer.Ordinal))
        {
            // The double-click gesture has just undone its provisional click. Rebuild
            // the same extension it showed, without changing the persistent draft.
            var extension = DraftExtension(s, id);
            if (extension is not { Accepted: true })
                return extension;
            shown = _plan.Concat(extension.Steps.Select(step => step.NodeId));
        }
        // Buy only the branch to the clicked target, not other highlighted branches
        // and never a shortcut outside the highlighted draft.
        return s.MutagenBalance is { } balance
            ? GenomePurchase.QuotePath(s.Map, _owned, shown, id, balance)
            : GenomePurchase.QuotePathRequirements(s.Map, _owned, shown, id);
    }

    /// <summary>All existing connections between studied/planned nodes, with at least one plan endpoint.
    /// This is a visual projection only: route selection, ordered plan validation and price remain unchanged.</summary>
    public IReadOnlyList<GenomeEdge> PlanEdges()
    {
        if (Snapshot is not { } s || _plan.Length == 0)
            return ImmutableArray<GenomeEdge>.Empty;

        // The authorized owned set and the locally validated draft already form a
        // connected set. Never infer new edges, relight owned-only edges, or light an
        // edge to an unplanned node. Alternative links inside the draft are visible.
        var connected = new HashSet<string>(_owned, StringComparer.Ordinal);
        connected.UnionWith(_plan);
        return ImmutableArray.CreateRange(s.Map.Edges.Where(edge =>
            connected.Contains(edge.From) && connected.Contains(edge.To) &&
            (!_owned.Contains(edge.From) || !_owned.Contains(edge.To))));
    }

    public string? PlannedSpecies => Snapshot is { } s
        ? s.Map.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Transition && _plan.Contains(n.Id, StringComparer.Ordinal))?.TargetSpeciesId
        : null;

    public GameGenomeForecast? OriginalForecast() => Snapshot is { } s
        ? GameGenomeAdapter.ForecastObservedToxins(s.Baseline, s.Map, LearnedGenome.ForMap(s.Map, []), s.PriorHarvests, s.ReadyToxinLevel) : null;

    /// <summary>Always starts at original, read-only snapshot. Never applies effects or projects old genes onto new species.</summary>
    public GameGenomeForecast? Preview() => Snapshot is { } s && _plan.Length > 0 && PlannedSpecies == null
        ? GameGenomeAdapter.ForecastObservedToxins(s.Baseline, s.Map, LearnedGenome.ForMap(s.Map, _owned.Concat(_plan), harvestMode:
            SelectorHarvestOrder.AfterPurchaseMode(s.Map, _owned, _plan, s.HarvestModeOverride, s.HarvestSingleOverride)), s.PriorHarvests, s.ReadyToxinLevel)
        : null;

    public SelectorQuoteRequest? BeginQuote(SelectorConfirmMode mode, string? target = null, bool quoteOnly = false)
    {
        if (!Editable || Snapshot is not { CanPurchase: true, MutagenBalance: not null } s ||
            mode == SelectorConfirmMode.Plan && quoteOnly && _pending != null)
            return null;
        // Both study gestures explicitly confirm an exact displayed price. Legacy
        // read-only plan quotes still work, but never start a second pending purchase.
        // A path remains independent of the other draft branches.
        var executeImmediately = mode == SelectorConfirmMode.Path || !quoteOnly;
        if (executeImmediately)
            _pending = null;
        var quote = mode == SelectorConfirmMode.Plan ? PlanQuote() : target == null ? null : PathQuote(target);
        if (quote is not { Accepted: true })
        {
            RequestState = quote?.Error == PurchaseError.InsufficientFunds
                ? SelectorRequestState.InsufficientFunds : SelectorRequestState.Rejected;
            _requestAge = 0;
            RevisedPrice = null;
            ServerMessage = null;
            Changed?.Invoke();
            return null;
        }
        var path = ImmutableArray.CreateRange(quote.Steps.Select(step => step.NodeId));
        var request = new SelectorQuoteRequest(checked(++_sequence), s.SessionId, s.SampleId, s.Revision, s.Map.RoundSeed,
            s.Map.SpeciesId, mode, target, mode == SelectorConfirmMode.Path ? path : ImmutableArray.CreateRange(_plan),
            path, quote.Cost, s.StateVersion, executeImmediately);
        if (executeImmediately)
        {
            // The button or double-click already confirms these exact steps and cost.
            // One server request issues and consumes its own ticket. No local debit.
            _inFlight = request;
            RequestState = SelectorRequestState.Purchasing;
        }
        else
        {
            _pending = request;
            RequestState = SelectorRequestState.Quoting;
        }
        _requestAge = 0;
        RevisedPrice = null;
        ServerMessage = null;
        Changed?.Invoke();
        return request;
    }

    /// <summary>
    /// Matching quote + original user intent authorizes a submission. A cost/path/revision mismatch
    /// stops the request; no auto-debit, no mutation or owned update. Server must enforce token/atomic validation.
    /// </summary>
    public SelectorPurchaseRequest? AcceptAuthorityQuote(SelectorQuoteResponse reply)
    {
        if (_pending is not { } request || reply.RequestId != request.RequestId)
            return null;
        _pending = null;
        _requestAge = 0;
        if (Snapshot is not { } s || request.SessionId != s.SessionId || request.SampleId != s.SampleId ||
            request.Revision != s.Revision || request.StateVersion != s.StateVersion
            || reply.SessionId != request.SessionId || reply.SampleId != request.SampleId || reply.Revision != request.Revision
            || reply.RoundSeed != request.RoundSeed || reply.SpeciesId != request.SpeciesId)
        {
            RequestState = SelectorRequestState.ChangedQuote;
            Changed?.Invoke();
            return null;
        }
        if (!reply.Accepted || !s.CanPurchase)
        {
            RequestState = SelectorRequestState.Rejected;
            ServerMessage = reply.Message;
            Changed?.Invoke();
            return null;
        }
        if (reply.Cost != request.ExpectedCost || !reply.OrderedNodes.SequenceEqual(request.ExpectedOrderedPath, StringComparer.Ordinal))
        {
            RevisedPrice = reply.Cost;
            RequestState = SelectorRequestState.ChangedQuote;
            Changed?.Invoke();
            return null;
        }

        _inFlight = request;
        RequestState = SelectorRequestState.Purchasing;
        Changed?.Invoke();
        return new SelectorPurchaseRequest(request, reply.QuoteHandle);
    }

    /// <summary>Explicit rejection from the authority; success waits for SetSnapshot at a new revision.</summary>
    public void RejectPurchase(long requestId, string? reason)
    {
        if (_inFlight?.RequestId != requestId && _pending?.RequestId != requestId)
            return;
        _inFlight = _pending = null;
        _requestAge = 0;
        RequestState = SelectorRequestState.Rejected;
        ServerMessage = reason;
        Changed?.Invoke();
    }

    /// <summary>Only a lost/missing reply can time out. No artificial gesture delay,
    /// automatic retry, local deduction, or claim that a timed-out debit failed.</summary>
    public void AdvanceRequestTime(float deltaSeconds)
    {
        if (_pending == null && _inFlight == null || !float.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return;
        _requestAge += deltaSeconds;
        if (_requestAge < RequestTimeoutSeconds)
            return;
        _inFlight = _pending = null;
        _requestAge = 0;
        RequestState = SelectorRequestState.TimedOut;
        RevisedPrice = null;
        ServerMessage = null;
        Changed?.Invoke();
    }
}
