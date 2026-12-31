using System.Collections.Generic;
using System;
using System.Linq;
using System.Globalization;
using System.Numerics;
using Content.Shared.Botany.Components;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Client.Botany.UI;

/// <summary>Native selector window. Data comes from the future BUI, never from test controls or local debits.</summary>
public sealed class PlantSelectorWindow : BotanyWindow
{
    private static readonly Color Mint = Color.FromHex("#AFF0D2");
    private static readonly Color Cyan = Color.FromHex("#90D1EA");
    private static readonly Color Gold = Color.FromHex("#F2BB67");
    private static readonly Color Muted = Color.FromHex("#92C4C6");
    private static readonly Color Worse = Color.FromHex("#E5A292");
    private readonly SelectorWindowModel _model = new();
    private readonly SelectorPurchaseVisualState _purchaseVisual = new();
    private readonly SelectorGenomeMapControl _map = new();
    private readonly RichTextLabel _specimen = new();
    private readonly Label _mapInfo = new();
    private readonly LineEdit _search = new() { HorizontalExpand = true, MinWidth = 68, StyleClasses = { "AnalyzerSearchField" } };
    private readonly Button _centerMap = new() { StyleClasses = { "AnalyzerActionButton" } };
    private readonly Button _clearSearch = new() { StyleClasses = { "AnalyzerActionButton" } };
    private readonly RichTextLabel _forecast = new();
    private readonly AnalyzerTable _stats = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 1 };
    private readonly Label _learned = new();
    private readonly Label _balance = new() { ClipText = true };
    private readonly RichTextLabel _nodeName = new();
    private readonly Label _nodeKind = new();
    private readonly RichTextLabel _nodeDescription = new();
    private readonly Label _cost = new() { ClipText = true };
    private readonly Label _rest = new() { ClipText = true };
    private readonly RichTextLabel _planInfo = new();
    private readonly RichTextLabel _status = new();
    private readonly Button _rollback = new() { StyleClasses = { "AnalyzerActionButton" } };
    private readonly Button _uniqueStudy = new() { StyleClasses = { "AnalyzerActionButton" }, Visible = false };
    private readonly OptionButton _synthesisChoice = new() { StyleClasses = { "AnalyzerActionButton" }, PrefixMargin = false };
    private string[] _synthesisChoices = [];
    private string? _selectedSynthesis;
    private string? _selectedUnique;
    public event Action<string, string?>? UniqueStudyRequested;
    private readonly Button _study = new() { StyleClasses = { "AnalyzerActionButton" } };
    private readonly RichTextLabel _effects = new();
    private readonly List<Row> _rows = [];
    private bool _updatingSnapshot;
    private bool _compactToolbar;
    private int _gestureEpoch;
    private string? _hovered;

    private sealed record Row(Label Value, Label Delta, Func<GamePlantStats, decimal?>? Read,
        bool LowerIsBetter = false, int Special = 0);

    public event Action<SelectorQuoteRequest>? QuoteRequested;
    public event Action<SelectorPurchaseRequest>? PurchaseRequested;

    public PlantSelectorWindow()
    {
        Title = T("title");
        Resizable = true;
        var shell = new PanelContainer { MouseFilter = MouseFilterMode.Ignore };
        shell.SetOnlyStyleClass("AnalyzerShell");
        ContentsContainer.AddChild(shell);
        var scroll = new ScrollContainer { Margin = new Thickness(6), VScrollEnabled = false, HScrollEnabled = false };
        var columns = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 6, MinWidth = 780, HorizontalExpand = true, VerticalExpand = true };
        scroll.AddChild(columns);
        ContentsContainer.AddChild(scroll);

        var leftPanel = new PanelContainer { MinWidth = 235, MaxWidth = 235, VerticalExpand = true };
        leftPanel.SetOnlyStyleClass("AnalyzerPanel");
        var left = Vertical(4);
        left.Margin = new Thickness(7, 5);
        leftPanel.AddChild(left);
        var right = Side(265, out var rightScroll);
        columns.AddChild(leftPanel);
        var center = Vertical(4);
        center.HorizontalExpand = center.VerticalExpand = true;
        center.MinWidth = 260;
        columns.AddChild(center);
        columns.AddChild(rightScroll);

        // Left: specimen, current/forecast readings, actual balance.
        left.AddChild(Heading("sample"));
        _specimen.SetOnlyStyleClass("AnalyzerName");
        left.AddChild(_specimen);
        AnalyzerTypography.UseTooltip(_specimen);
        _forecast.Visible = false;
        left.AddChild(_forecast);
        AnalyzerTypography.UseTooltip(_forecast);
        left.AddChild(Heading("balance"));
        _balance.SetOnlyStyleClass("AnalyzerValue");
        _balance.FontColorOverride = Gold;
        AnalyzerTypography.UseTooltip(_balance);
        left.AddChild(_balance);
        _learned.SetOnlyStyleClass("AnalyzerCaption");
        left.AddChild(_learned);
        // Keep specimen, balance and progress fixed. Only the characteristics can scroll.
        var readings = new ScrollContainer
        {
            Name = "SelectorReadingsScroll",
            HScrollEnabled = false,
            VScrollEnabled = true,
            VerticalExpand = true,
            MinHeight = 32,
        };
        readings.AddChild(_stats);
        left.AddChild(readings);
        AddRow("yield", s => s.Yield);
        AddRow("potency", s => s.Potency);
        AddRow("maturation", s => s.Maturation, true);
        AddRow("harvest", null, special: 1);
        AddRow("interval", s => s.HarvestMode is HarvestType.Repeat or HarvestType.SelfHarvest ? s.Production : null, true);
        AddRow("lifespan", s => s.Lifespan);
        AddRow("endurance", s => s.Endurance);
        AddRow("other", null, special: 2);
        AddRow("food", null, special: 3);
        AddRow("fruit-rate", null, special: 4);
        AddRow("other-rate", null, special: 5);
        AddRow("food-rate", null, special: 6);
        AddRow("water", s => s.WaterConsumption, true);
        AddRow("nutrients", s => s.NutrientConsumption, true);
        AddRow("toxins", s => s.ToxinsTolerance);
        AddRow("recovery", s => s.RecoveryMultiplier);
        AddRow("temperature-range", s => s.TemperatureRangeK);
        AddRow("seeds", s => s.SeedsPerHarvest);
        AddRow("freshness", s => s.FreshnessMinutes);
        // One map toolbar. Reserve its fixed buttons before letting search expand.
        var searchBar = new AnalyzerFlexibleRow
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 4,
            HorizontalExpand = true,
        };
        _search.PlaceHolder = T("search-placeholder");
        _search.Name = "GenomeSearch";
        _search.OnTextChanged += _ => RefreshSearch();
        searchBar.AddChild(_search);
        _clearSearch.Text = "\u00D7";
        _clearSearch.ToolTip = T("search-clear");
        _clearSearch.Name = "GenomeSearchClear";
        _clearSearch.MinWidth = 28;
        _clearSearch.OnPressed += _ => _search.SetText("", invokeEvent: true);
        searchBar.AddChild(_clearSearch);

        var toolbar = new AnalyzerFlexibleRow
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 6,
            BeforeMeasureWidth = UpdateToolbarDensity,
        };
        _mapInfo.SetOnlyStyleClass("AnalyzerCaption");
        AnalyzerTypography.UseTooltip(_mapInfo);
        toolbar.AddChild(_mapInfo);
        toolbar.AddChild(searchBar);
        _centerMap.Text = T("center");
        _centerMap.ToolTip = T("center");
        _centerMap.MinHeight = 24;
        _centerMap.OnPressed += _ => _map.ResetView();
        toolbar.AddChild(_centerMap);
        center.AddChild(toolbar);
        center.AddChild(_map);

        // Right: hover details, full local quote and only the two confirmed plan actions.
        right.AddChild(Heading("node"));
        _nodeName.SetOnlyStyleClass("AnalyzerName");
        right.AddChild(_nodeName);
        _nodeKind.SetOnlyStyleClass("AnalyzerCaption");
        right.AddChild(_nodeKind);
        right.AddChild(_nodeDescription);
        AnalyzerTypography.UseTooltip(_nodeDescription);
        _synthesisChoice.Visible = false;
        right.AddChild(_synthesisChoice);
        _uniqueStudy.Text = T("study-node");
        AnalyzerTypography.UseTooltip(_uniqueStudy);
        _uniqueStudy.OnPressed += _ => StudySelectedUnique();
        right.AddChild(_uniqueStudy);
        right.AddChild(Heading("plan"));
        right.AddChild(_planInfo);
        _cost.SetOnlyStyleClass("AnalyzerValue");
        _cost.FontColorOverride = Gold;
        AnalyzerTypography.UseTooltip(_cost);
        right.AddChild(_cost);
        _rest.SetOnlyStyleClass("AnalyzerCaption");
        AnalyzerTypography.UseTooltip(_rest);
        _rest.Visible = false;
        right.AddChild(_rest);
        var actions = new AnalyzerFlexibleRow
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 4,
        };
        _rollback.Text = T("rollback-short");
        _rollback.ToolTip = T("rollback");
        _rollback.HorizontalExpand = true;
        _rollback.OnPressed += _ => { _gestureEpoch = -1; _model.Rollback(); };
        actions.AddChild(_rollback);
        _study.Text = T("study-short");
        _study.ToolTip = T("study");
        _study.HorizontalExpand = true;
        _study.OnPressed += _ => Request(SelectorConfirmMode.Plan);
        actions.AddChild(_study);
        right.AddChild(actions);
        // The selected label may have a long localized reagent name. Keep the
        // normal dropdown triangle and fixed side panel; the complete selected
        // name is always available on hover. Popup choices use our existing button style.
        _synthesisChoice.OptionStyleClasses.Add("AnalyzerActionButton");
        foreach (var row in _synthesisChoice.Children.OfType<BoxContainer>())
            foreach (var label in row.Children.OfType<Label>().Where(l => l.HasStyleClass(OptionButton.StyleClassOptionButton)))
                label.ClipText = true;
        AnalyzerTypography.UseTooltip(_synthesisChoice);
        _synthesisChoice.OnItemSelected += args =>
        {
            _synthesisChoice.SelectId(args.Id);
            _selectedSynthesis = args.Id >= 0 && args.Id < _synthesisChoices.Length
                ? _synthesisChoices[args.Id] : null;
            RefreshNode();
        };
        right.AddChild(_status);
        right.AddChild(Heading("effects"));
        right.AddChild(_effects);

        _map.NodeHovered += id =>
        {
            _hovered = id;
            if (_selectedUnique == null)
                RefreshNode();
        };
        _map.NodeClicked += OnMapNodeClicked;
        _map.TogglePlan = (id, wasPlanned) =>
        {
            _gestureEpoch = _model.SnapshotEpoch;
            var undo = _model.Toggle(id, wasPlanned);
            if (undo == null)
                return null;
            // Single-click display updates immediately. Only the provisional rollback
            // on a second click is batched with the ensuing send, avoiding two full
            // stat/markup redraws before the network intent leaves the client.
            return () =>
            {
                var previous = _updatingSnapshot;
                _updatingSnapshot = true;
                try { undo(); }
                finally { _updatingSnapshot = previous; }
            };
        };
        _map.NodeDoubleClicked += id =>
        {
            if (_gestureEpoch == _model.SnapshotEpoch)
                Request(SelectorConfirmMode.Path, id);
            else
                Refresh();
        };
        _model.Changed += () =>
        {
            if (_updatingSnapshot)
                return;
            Refresh();
            UpdatePurchaseVisual();
        };

        InitializeLayout(scroll, columns, new Vector2(1060, 675));
        AnalyzerTypography.Apply(ContentsContainer);
        AnalyzerTypography.Apply(WindowTitle);
        Refresh();
    }

    /// <summary>Accept only a server-authenticated snapshot from the current bound UI session.</summary>
    public void SetSnapshot(SelectorWindowSnapshot state)
    {
        _updatingSnapshot = true;
        try
        {
            if (_model.SetSnapshot(state))
            {
                CancelPurchaseVisual();
                _hovered = null;
                _selectedUnique = null;
                _selectedSynthesis = null;
                _synthesisChoice.Clear();
                _synthesisChoices = [];
                _map.SetMap(state.Map.Nodes.Select(n =>
                {
                    var text = NodeText(state, n);
                    return new SelectorMapNode(n.Id, ToNodeKind(n.Kind),
                        SelectorGenomeMapControl.FromPolar(n.Position.AngleTenths, n.Position.Radius),
                        text.Name, Glyph(n), text.Description,
                        n.Kind == NodeKind.Unique ? SearchAliases(n) + " " + UniquePrice(state, n.Id) : SearchAliases(n));
                }).ToArray(),
                    state.Map.Edges.Select(e => new SelectorMapEdge(e.From, e.To)));
            }
        }
        finally
        {
            _updatingSnapshot = false;
        }
        Refresh();
        UpdatePurchaseVisual();
    }

    /// <summary>Only matching authoritative quote triggers purchase intent; the actual balance remains untouched.</summary>
    public void SetAuthorityQuote(SelectorQuoteResponse quote)
    {
        if (PurchaseRequested == null)
        {
            _model.RejectPurchase(quote.RequestId, T("unavailable"));
            return;
        }
        // Legacy quote-confirm also sends first; merely changing request status
        // must not rebuild the plan forecast before the second message leaves.
        _updatingSnapshot = true;
        try
        {
            if (_model.AcceptAuthorityQuote(quote) is { } request)
            {
                BeginPurchaseVisual(request.Quote);
                PurchaseRequested.Invoke(request);
            }
        }
        finally { _updatingSnapshot = false; }
        RefreshPurchaseStatus(_model.PlanQuote());
        UpdatePurchaseVisual();
    }

    public void RejectPurchase(long requestId, string? reason = null) => _model.RejectPurchase(requestId, reason);

    private void Request(SelectorConfirmMode mode, string? id = null)
    {
        // The provisional first-click route was already undone by the gesture.
        // Publish this local map selection before sending, not after a server reply.
        if (mode == SelectorConfirmMode.Path)
            RefreshMapSelection();
        if (QuoteRequested == null || PurchaseRequested == null)
        {
            Refresh();
            return;
        }
        // Send the intent before rebuilding all stat labels and preview markup.
        _updatingSnapshot = true;
        try
        {
            if (_model.BeginQuote(mode, id) is { } request)
            {
                if (request.ExecuteImmediately)
                    BeginPurchaseVisual(request);
                QuoteRequested.Invoke(request);
            }
        }
        finally { _updatingSnapshot = false; }
        if (mode == SelectorConfirmMode.Plan)
            RefreshPurchaseStatus(_model.PlanQuote());
        else
            Refresh(refreshMap: false);
        UpdatePurchaseVisual();
    }

    private void BeginPurchaseVisual(SelectorQuoteRequest request)
    {
        var owned = _model.Owned;
        _purchaseVisual.Begin(request, owned);
        _map.BeginPurchase(owned, request.ExpectedOrderedPath);
    }

    private void UpdatePurchaseVisual()
    {
        if (_purchaseVisual.Observe(_model.Snapshot, _model.Locked) is not { } acquired)
            return;
        if (acquired.Count == 0)
            _map.CancelPurchase();
        else
            _map.CompletePurchase(acquired);
    }

    private void CancelPurchaseVisual()
    {
        _purchaseVisual.Cancel();
        _map.CancelPurchase();
    }

    protected override void ExitedTree()
    {
        CancelPurchaseVisual();
        base.ExitedTree();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        _model.AdvanceRequestTime(args.DeltaSeconds);
    }

    private void RefreshMapSelection() =>
        _map.SetSelection(_model.Owned, _model.Plan,
            _model.PlanEdges().Select(e => new SelectorMapEdge(e.From, e.To)));

    private void RefreshPurchaseStatus(PurchaseQuote? cost)
    {
        var state = _model.Snapshot;
        var waiting = _model.RequestState is SelectorRequestState.Quoting or SelectorRequestState.Purchasing;
        _rollback.Disabled = _model.Locked || _model.Plan.Count == 0;
        _study.Text = T(waiting ? "purchasing" : "study-short");
        _study.Disabled = state == null || !state.CanPurchase || state.MutagenBalance == null ||
            cost is not { Accepted: true } || waiting || QuoteRequested == null || PurchaseRequested == null;

        var status = _model.RequestState switch
        {
            SelectorRequestState.Quoting or SelectorRequestState.Purchasing => "",
            SelectorRequestState.Rejected => T("rejected"),
            SelectorRequestState.ChangedQuote => T("changed-quote"),
            SelectorRequestState.InsufficientFunds => Loc.GetString("plant-selector-payment-insufficient"),
            SelectorRequestState.TimedOut => T("timed-out"),
            _ => state?.CanPurchase == true ? "" : T("unavailable")
        };
        if (_model.RevisedPrice is { } revised)
            status += (status.Length > 0 ? "\n" : "") + T("authority-price", ("amount", Amount(revised)));
        if (!string.IsNullOrEmpty(_model.ServerMessage))
            status += (status.Length > 0 ? "\n" : "") + _model.ServerMessage;
        _status.Visible = status.Length > 0;
        _status.SetMessage(status, Muted);

    }

    private void Refresh(bool refreshMap = true)
    {
        var state = _model.Snapshot;
        if (refreshMap)
            RefreshMapSelection();
        var cost = _model.PlanQuote();
        RefreshPurchaseStatus(cost);

        if (state == null)
        {
            _specimen.SetMessage(T("no-sample"), Mint);
            SetExactText(_balance, "—");
            SetExactText(_cost, "—");
            _learned.Text = "—";
            _specimen.ToolTip = null;
            _forecast.Visible = false;
            _forecast.ToolTip = null;
            RefreshSearch();
            _planInfo.SetMessage(T("plan-count", ("count", 0)), Cyan);
            _rest.Visible = false;
            _rest.ToolTip = null;
            _effects.SetMessage(T("no-effects"), Muted);
            _status.Visible = true;
            _status.SetMessage(T("unavailable"), Muted);
            RefreshNode();
            return;
        }

        _specimen.SetMessage(state.SpecimenName, Mint);
        RefreshSearch();
        _learned.Text = T("learned", ("count", Math.Max(0, _model.Owned.Count - 1)));
        SetExactText(_balance, state.ExactMutagenCents is { } exact
            ? T("amount", ("value", SelectorWindowModel.FormatStoredMutagen(exact, CultureInfo.CurrentCulture)))
            : state.MutagenBalance is { } available ? Amount(available) : T("unavailable"));
        var initial = _model.OriginalForecast();
        var forecast = _model.Preview();
        var transition = _model.PlannedSpecies != null;
        var hasPlan = _model.Plan.Count > 0;
        var forecastText = transition ? T("transition-preview") : forecast != null
            ? T("forecast", ("count", _model.Plan.Count)) : hasPlan ? T("unavailable") : T("current");
        forecastText += "\n" + (state.PriorHarvests is { } history
            ? T("harvest-history", ("count", history)) : T("unknown-harvest-history"));
        // Current/history prose no longer occupies the left panel. Keep full context in a local
        // tooltip, and show a small forecast marker only while a plan is actually selected.
        _specimen.ToolTip = forecastText;
        _forecast.Visible = hasPlan;
        _forecast.ToolTip = forecastText;
        if (hasPlan)
            _forecast.SetMessage(transition ? T("transition-preview-short") :
                forecast != null ? T("forecast-short", ("count", _model.Plan.Count)) : T("unavailable"), Cyan);
        var projected = forecast?.Projected ?? state.CurrentStats;
        var beforeRate = SelectorForecastInsights.ExpectedFruitPerMinute(state.Baseline.Stats);
        var nextRate = SelectorForecastInsights.ExpectedFruitPerMinute(projected);
        var nextFood = forecast != null ? forecast.ProjectedFoodTotal : state.CurrentFoodTotal;
        var nextOther = forecast != null ? forecast.ProjectedOtherTotal : state.CurrentOtherTotal;
        foreach (var row in _rows)
        {
            if (row.Special == 1)
            {
                var old = state.Baseline.Stats.HarvestMode;
                var next = projected.HarvestMode;
                row.Value.Text = next == null ? "—" : Loc.GetString("botany-ui-harvest-type-value", ("type", next.ToString()!));
                row.Delta.Text = "";
                row.Value.ToolTip = null;
                row.Value.FontColorOverride = null;
                if (old.HasValue && next.HasValue && old != next)
                {
                    var before = Loc.GetString("botany-ui-harvest-type-value", ("type", old.ToString()!));
                    row.Value.ToolTip = $"{before} → {row.Value.Text}";
                    row.Value.Text = $"→ {row.Value.Text}";
                    row.Value.FontColorOverride = Cyan;
                }
            }
            else
            {
                decimal? b = row.Special switch
                {
                    2 => initial?.ProjectedOtherTotal,
                    3 => initial?.ProjectedFoodTotal,
                    4 => beforeRate,
                    5 => beforeRate * initial?.ProjectedOtherTotal,
                    6 => beforeRate * initial?.ProjectedFoodTotal,
                    _ => row.Read!(state.Baseline.Stats)
                };
                decimal? v = row.Special switch
                {
                    2 => nextOther,
                    3 => nextFood,
                    4 => nextRate,
                    5 => nextRate * nextOther,
                    6 => nextRate * nextFood,
                    _ => row.Read!(projected)
                };
                row.Value.Text = v?.ToString("0.##") ?? "—";
                var delta = v - b;
                row.Delta.Text = delta == null ? "" : $"{delta:+0.##;−0.##;0}";
                row.Delta.FontColorOverride = delta switch
                {
                    > 0 => row.LowerIsBetter ? Worse : Mint,
                    < 0 => row.LowerIsBetter ? Mint : Worse,
                    _ => Muted
                };
            }
        }

        foreach (var row in _rows)
            row.Delta.Visible = !string.IsNullOrEmpty(row.Delta.Text);

        var planWarning = SelectorForecastInsights.WillLoseYield(state.CurrentStats, forecast);
        var planText = T("plan-count", ("count", _model.Plan.Count));
        if (planWarning)
            planText += "\n" + T("plan-zero-yield");
        _planInfo.SetMessage(planText, planWarning ? Gold : Cyan);
        SetExactText(_cost, T("plan-price", ("amount", cost is { Steps.Count: > 0 } ? Amount(cost.Cost) :
            hasPlan ? "-" : Amount(BigInteger.Zero))));
        _rest.Visible = cost is { Steps.Count: > 0 } && state.MutagenBalance.HasValue;
        if (cost is { Steps.Count: > 0 } && state.MutagenBalance is { } balance)
        {
            SetExactText(_rest, balance >= cost.Cost ? T("remaining", ("amount", Amount(balance - cost.Cost))) :
                T("not-enough", ("amount", Amount(cost.Cost - balance))));
            _rest.FontColorOverride = balance >= cost.Cost ? Cyan : Worse;
        }

        else
            _rest.ToolTip = null;

        var effects = _model.Owned.Where(id => id != "root")
            .Select(id => NodeText(state, state.Map.Nodes.First(n => n.Id == id)).Name).OrderBy(n => n).ToArray();
        var effectText = effects.Length == 0 ? T("no-effects") : string.Join("\n", effects);
        if (forecast is { PendingGameplayEffects.Count: > 0 } or { ChemistryAllocationUnavailable: true } ||
            state.CurrentChemistryAllocationUnavailable)
            effectText += "\n" + T("pending-effects");
        _effects.SetMessage(effectText, Muted);
        RefreshNode();
    }

    private void RefreshSearch()
    {
        _map.SetSearch(_search.Text);
        _clearSearch.Disabled = _search.Text.Length == 0;
        RefreshMapCount();
    }

    private void UpdateToolbarDensity(float width)
    {
        var compact = !float.IsFinite(width) || width < 430;
        if (_compactToolbar == compact)
            return;
        _compactToolbar = compact;
        _centerMap.Text = T(compact ? "center-compact" : "center");
        _search.PlaceHolder = T(compact ? "search-placeholder-compact" : "search-placeholder");
        RefreshMapCount();
    }

    private void RefreshMapCount()
    {
        var state = _model.Snapshot;
        var key = _map.IsSearching ? "search-results" : "map-count";
        var count = _map.IsSearching ? _map.SearchMatchCount : Math.Max(0, (state?.Map.Nodes.Count ?? 1) - 1);
        _mapInfo.Text = state == null ? "" : T(_compactToolbar ? key + "-compact" : key, ("count", count));
        _mapInfo.ToolTip = state == null || !_compactToolbar ? null : T(key, ("count", count));
    }

    // Characteristic names shown in the left table are useful search aliases for
    // descriptions that refer to them only indirectly (e.g. "cycles", "fruit").
    private static string SearchAliases(GenomeNode node)
    {
        if (node.PropertyId == null || !EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect))
            return "";
        return string.Join(" ", effect.Terms.Select(term => term.Target switch
        {
            EffectTarget.Yield => T("yield"),
            EffectTarget.Potency => T("potency"),
            EffectTarget.MaturationCycles => T("maturation"),
            EffectTarget.HarvestInterval => T("interval"),
            EffectTarget.Lifespan or EffectTarget.AgingAfterHarvest => T("lifespan"),
            EffectTarget.ExistingOtherSubstances => T("other"),
            EffectTarget.ExistingFoodSubstances => T("food"),
            EffectTarget.ExistingSubstances or EffectTarget.RandomCompositionChange => T("other") + " " + T("food"),
            EffectTarget.WaterPerCycle or EffectTarget.GrowthWithoutWater or EffectTarget.WaterStarvationDamage => T("water"),
            EffectTarget.FeedPerCycle => T("nutrients"),
            EffectTarget.ToxinTolerance => T("toxins"),
            EffectTarget.FreshnessMinutes => T("freshness"),
            EffectTarget.SeedsPerHarvest => T("seeds"),
            EffectTarget.SingleHarvest => T("harvest"),
            EffectTarget.HealthRecoveryRate => T("recovery"),
            EffectTarget.TemperatureToleranceSpanK => T("temperature-range"),
            _ => ""
        }).Distinct(StringComparer.Ordinal));
    }

    private void OnMapNodeClicked(string? id)
    {
        _selectedUnique = id != null && _model.Snapshot is { } state &&
            state.Map.NodesById.TryGetValue(id, out var node) && node.Kind == NodeKind.Unique ? id : null;
        _map.SetFocusedNode(_selectedUnique);
        RefreshNode();
    }

    private static string? UniquePrice(SelectorWindowSnapshot state, string id)
    {
        if (state.UniquePrices?.Where(p => p.NodeId == id).ToArray() is not { Length: > 0 } cost)
            return null;
        return T("unique-price", ("cost", string.Join(" + ", cost.Select(p =>
            (p.Cents / 100m).ToString("0.##", CultureInfo.CurrentCulture) + " " + ChemicalName(p.ReagentId)))));
    }

    private void StudySelectedUnique()
    {
        if (_selectedUnique is not { } id || _model.Snapshot is not { CanPurchase: true } state ||
            _model.Locked || _model.Owned.Contains(id) ||
            !state.Map.NodesById.TryGetValue(id, out var node) || node.Kind != NodeKind.Unique || UniquePrice(state, id) == null)
            return;
        string? reagent = null;
        if (id == "unique-synthesis")
        {
            if (_selectedSynthesis is not { } selected || state.Baseline.Recipe is not { } recipe ||
                !SelectiveSynthesisCurve.TryCreate(recipe, selected, out _))
                return;
            reagent = selected;
        }
        UniqueStudyRequested?.Invoke(id, reagent);
    }

    private void RefreshNode()
    {
        var state = _model.Snapshot;
        var choices = state?.Baseline.Recipe?.Select(entry => entry.Id).ToArray() ?? [];
        if (!_synthesisChoices.SequenceEqual(choices))
        {
            _synthesisChoice.Clear();
            _synthesisChoices = choices;
            for (var i = 0; i < choices.Length; i++)
                _synthesisChoice.AddItem(ChemicalName(choices[i]), i);
            var selected = Array.IndexOf(choices, _selectedSynthesis);
            if (selected < 0 && choices.Length > 0)
                selected = 0;
            _selectedSynthesis = selected >= 0 ? choices[selected] : null;
            if (selected >= 0)
                _synthesisChoice.SelectId(selected);
        }
        _synthesisChoice.ToolTip = _selectedSynthesis is { } selectedReagent ? ChemicalName(selectedReagent) : null;
        var noSynthesisSource = _selectedSynthesis == null || state?.Baseline.Recipe is not { } recipe ||
            !SelectiveSynthesisCurve.TryCreate(recipe, _selectedSynthesis, out _);
        var node = state?.Map.Nodes.FirstOrDefault(n => n.Id == (_selectedUnique ?? _hovered));
        var selectedUnique = node is { Kind: NodeKind.Unique } && node.Id == _selectedUnique;
        var price = state != null && node is { Kind: NodeKind.Unique } ? UniquePrice(state, node.Id) : null;
        var synthesis = node?.Id == "unique-synthesis";
        var alreadyOwned = node != null && _model.Owned.Contains(node.Id);
        _synthesisChoice.Visible = selectedUnique && synthesis && !alreadyOwned;
        _uniqueStudy.Visible = selectedUnique;
        _uniqueStudy.Disabled = state == null || !state.CanPurchase || alreadyOwned || _model.Locked ||
            price == null || synthesis && noSynthesisSource || UniqueStudyRequested == null;
        _uniqueStudy.ToolTip = price + (synthesis && noSynthesisSource && !alreadyOwned
            ? "\n" + T("synthesis-no-source") : "");
        _nodeKind.Visible = _nodeDescription.Visible = state != null && node != null;
        if (state == null || node == null)
        {
            _nodeName.SetMessage(T("hover-node"), Muted);
            _nodeKind.Text = "";
            _nodeDescription.SetMessage("");
            _nodeDescription.ToolTip = null;
            return;
        }
        var details = NodeText(state, node);
        _nodeName.SetMessage(details.Name, node.Kind == NodeKind.Unique ? Gold : Mint);
        _nodeKind.Text = T(node.Kind switch { NodeKind.Root => "root", NodeKind.Minor => "minor", NodeKind.Major => "major", NodeKind.Keystone => "key", NodeKind.Unique => "unique", _ => "transition" });
        if (_model.Owned.Contains(node.Id))
            _nodeKind.Text += " · " + T("learned-short");
        else if (_model.Plan.Contains(node.Id))
            _nodeKind.Text += " · " + T("in-plan-short");

        // Brief effect summaries are presentation only. The authoritative full description
        // remains available on hover, including the warning about resetting old improvements.
        var full = details.Description.Replace("|", "\n");
        var text = full;
        if (node.Kind == NodeKind.Root)
            text = T("root-desc-short");
        else if (node.Kind == NodeKind.Transition)
            text = T("transition-desc-short").Replace("|", "\n");
        else if (node.PropertyId is { } property &&
            IoCManager.Resolve<ILocalizationManager>().TryGetString(
                $"plant-selector-window-effect-{property}-short", out var compact))
            text = compact.Replace("|", "\n");
        if (price != null)
        {
            text += "\n" + price;
            full += "\n" + price;
            if (synthesis && noSynthesisSource && !alreadyOwned)
            {
                text += "\n" + T("synthesis-no-source");
                full += "\n" + T("synthesis-no-source");
            }
        }
        var inactive = SelectorForecastInsights.IsNumericallyInactive(state.Baseline, state.Map,
            _model.Owned, _model.Plan, node, state.PriorHarvests, state.HarvestModeOverride, state.HarvestSingleOverride, state.ReadyToxinLevel);
        var cannotWait = node.PropertyId == "ripe" &&
            (_model.Preview()?.Projected ?? state.CurrentStats).HarvestMode == HarvestType.SelfHarvest;
        var noSeeds = node.PropertyId is "seeds" or "seedcrop" && _model.PlannedSpecies == null &&
            SelectorForecastInsights.IsSeedExtractionBlocked(state.Baseline.Stats.ExistingSeedlessTrait,
                state.Map, _model.Owned.Concat(_model.Plan));
        var warning = cannotWait ? T("effect-auto-ripeness") :
            noSeeds ? T("effect-seedless-warning") :
            inactive ? T("effect-inactive-now") : null;
        _nodeDescription.SetMessage(warning == null ? text : text + "\n" + warning,
            warning == null ? Color.White : Gold);
        if (warning != null)
            full += "\n" + warning;
        // Same-purchase priority differs from the last separately acquired harvest mode.
        // Retain the precise rule in the tooltip without the ambiguous legacy phrasing.
        _nodeDescription.ToolTip = node.PropertyId is "last" or "regen"
            ? text + "\n" + T("harvest-order-detail")
            : full;
    }

    private void AddRow(string key, Func<GamePlantStats, decimal?>? read, bool lower = false, int special = 0)
    {
        var title = new RichTextLabel();
        var fullTitle = T(key);
        if (IoCManager.Resolve<ILocalizationManager>().TryGetString(
                $"plant-selector-window-reading-{key}", out var shortTitle))
        {
            title.SetMessage(shortTitle, Muted);
            title.ToolTip = fullTitle;
        }
        else
            title.SetMessage(fullTitle, Muted);
        var value = new Label { Text = "-", HorizontalAlignment = HAlignment.Right };
        var delta = new Label { HorizontalAlignment = HAlignment.Right, Visible = false };
        value.SetOnlyStyleClass("AnalyzerValue");
        if (special == 1)
            AnalyzerTypography.UseTooltip(value);
        if (key is "water" or "nutrients")
        {
            var requirement = T(key + "-requirement");
            title.ToolTip = requirement;
            value.ToolTip = requirement;
            AnalyzerTypography.UseTooltip(value);
        }
        delta.SetOnlyStyleClass("AnalyzerDelta");
        _stats.AddChild(new SelectorReadingRow(title, value, delta, numeric: special != 1));
        _rows.Add(new(value, delta, read, lower, special));
    }

    private static BoxContainer Vertical(int gap) => new() { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = gap };
    private static BoxContainer Side(int width, out PanelContainer panel)
    {
        panel = new PanelContainer { MinWidth = width, MaxWidth = width, VerticalExpand = true };
        panel.SetOnlyStyleClass("AnalyzerPanel");
        var scroll = new ScrollContainer { HScrollEnabled = false, VScrollEnabled = true, VerticalExpand = true };
        var content = Vertical(5);
        content.Margin = new Thickness(7, 5);
        scroll.AddChild(content);
        panel.AddChild(scroll);
        return content;
    }
    private static AnalyzerHeading Heading(string key) => new() { Text = T(key) };
    private static string T(string key, params (string, object)[] args) => Loc.GetString("plant-selector-window-" + key, args);
    private static string Amount(BigInteger value) => T("amount", ("value", value.ToString("N0")));

    // Native Label measures unbounded text unless ClipText is enabled. Keep the
    // authoritative exact string even if an exceptionally large balance extends
    // beyond its fixed viewport, with the whole value visible in the tooltip.
    private static void SetExactText(Label label, string text)
    {
        label.Text = text;
        label.ToolTip = text;
    }

    private static string ChemicalName(string id)
    {
        var prototypes = IoCManager.Resolve<Robust.Shared.Prototypes.IPrototypeManager>();
        return prototypes.TryIndex<Content.Shared.Chemistry.Reagent.ReagentPrototype>(id, out var reagent)
            ? reagent.LocalizedName : id;
    }

    private static SelectorMapNodeKind ToNodeKind(NodeKind kind) => kind switch
    {
        NodeKind.Root => SelectorMapNodeKind.Root,
        NodeKind.Minor => SelectorMapNodeKind.Minor,
        NodeKind.Major => SelectorMapNodeKind.Major,
        NodeKind.Keystone => SelectorMapNodeKind.Keystone,
        NodeKind.Unique => SelectorMapNodeKind.Unique,
        _ => SelectorMapNodeKind.Transition
    };

    private static SelectorNodeText NodeText(SelectorWindowSnapshot state, GenomeNode node)
    {
        if (state.LocalizedNodes?.TryGetValue(node.Id, out var text) == true)
            return text;
        if (node.Kind == NodeKind.Root)
            return new(T("root"), T("root-desc"));
        if (node.Kind == NodeKind.Transition)
            return new(node.TargetSpeciesId ?? T("transition"), T("transition-desc"));
        if (node.PropertyId != null && EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect))
            return new(Loc.GetString(effect.NameLocId), Loc.GetString(effect.DescriptionLocId));
        return new(node.PropertyId ?? node.Id, T("unavailable"));
    }

    private static SelectorMapGlyph Glyph(GenomeNode node)
    {
        if (node.PropertyId == null || !EffectCatalog.ById.TryGetValue(node.PropertyId, out var effect) || effect.Terms.Count == 0)
            return SelectorMapGlyph.Default;
        return effect.Terms[0].Target switch
        {
            EffectTarget.Yield => SelectorMapGlyph.Yield,
            EffectTarget.Potency => SelectorMapGlyph.Potency,
            EffectTarget.MaturationCycles => SelectorMapGlyph.Time,
            EffectTarget.HarvestInterval or EffectTarget.SingleHarvest => SelectorMapGlyph.Cycle,
            EffectTarget.ExistingSubstances or EffectTarget.ExistingOtherSubstances or EffectTarget.ExistingFoodSubstances => SelectorMapGlyph.Chemistry,
            EffectTarget.WaterPerCycle or EffectTarget.GrowthWithoutWater => SelectorMapGlyph.Water,
            EffectTarget.ToxinTolerance or EffectTarget.TemperatureToleranceSpanK => SelectorMapGlyph.Shield,
            EffectTarget.SeedsPerHarvest => SelectorMapGlyph.Seed,
            EffectTarget.FreshnessMinutes => SelectorMapGlyph.Storage,
            EffectTarget.Lifespan or EffectTarget.HealthRecoveryRate => SelectorMapGlyph.Life,
            _ => SelectorMapGlyph.Default
        };
    }
}
