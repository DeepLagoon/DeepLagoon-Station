using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Shared.Botany;
using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Client.Botany.UI;

/// <summary>Converts only the server wire snapshot; never invents a balance or changes owned nodes.</summary>
[UsedImplicitly]
public sealed class PlantSelectorBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PlantSelectorWindow? _window;
    private BotanySelectorState? _snapshot;

    protected override void Open()
    {
        base.Open();
        // A mounted module keeps the same server-side session and owner,
        // but the selector is an independent, ordinary window. Restore its
        // own saved position, or open on the right without moving the analyzer.
        _window = this.CreateWindowCenteredRight<PlantSelectorWindow>();
        _window.UniqueStudyRequested += (node, reagent) =>
        {
            if (_snapshot is { } current)
                SendMessage(new SelectorUniqueStudyMessage(current.SessionId, current.StateVersion, current.Revision, node, reagent));
        };
        _window.QuoteRequested += req => SendPlan(req, false);
        _window.PurchaseRequested += req => SendPlan(req.Quote, true);
        if (State is BotanySelectorState state)
            LoadSnapshot(state);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is BotanySelectorState selector)
            LoadSnapshot(selector);
    }

    private void LoadSnapshot(BotanySelectorState state)
    {
        if (_window == null || _snapshot is { } old && old.SessionId == state.SessionId &&
            old.StateVersion >= state.StateVersion)
            return;

        _snapshot = state;
        var sample = new GameGenomeBaseline(state.SpeciesId, state.NameLocId, state.Baseline.ToStats(),
            state.Recipe?.Select(r => r.ToRecipe()).ToArray());
        var texts = state.Nodes.ToDictionary(n => n.Id, SelectorNodeText.FromWire, StringComparer.Ordinal);
        BigInteger? balance = state.PaymentAvailable &&
            BigInteger.TryParse(state.AvailableMutagen, NumberStyles.None, CultureInfo.InvariantCulture, out var units)
            && units >= 0 ? units : null;
        BigInteger? stockCents = state.PaymentAvailable &&
            BigInteger.TryParse(state.StoredMutagenCents, NumberStyles.None, CultureInfo.InvariantCulture, out var cents)
            && cents >= 0 ? cents : null;
        // The spendable whole-unit budget must match the exact physical amount;
        // inconsistent or unavailable wire data cannot enable a purchase.
        if (stockCents is not { } exact || balance != exact / 100)
        {
            balance = null;
            stockCents = null;
        }

        _window.SetSnapshot(new SelectorWindowSnapshot(state.SessionId, state.Target.ToString(), state.Revision,
            state.StateVersion, state.ToMap(), state.NameLocId is { } loc ? Loc.GetString(loc) : state.SpeciesId,
            sample, state.Current.ToStats(), (decimal?)state.CurrentFoodTotal, (decimal?)state.CurrentOtherTotal,
            state.PriorHarvests, state.Owned, balance, state.CanPurchase && balance.HasValue, texts,
            stockCents,
            state.CurrentChemistryAllocationUnavailable, state.HarvestSingleOverride, state.HarvestModeOverride,
            state.ReadyToxinLevel, state.UniquePrices));
    }

    private void SendPlan(SelectorQuoteRequest request, bool confirm)
    {
        if (_snapshot is not { } state || request.SessionId != state.SessionId ||
            request.SampleId != state.Target.ToString() || request.Revision != state.Revision || request.StateVersion != state.StateVersion)
        {
            _window?.RejectPurchase(request.RequestId, Loc.GetString("plant-selector-window-changed-quote"));
            return;
        }
        SendMessage(new SelectorPlanMessage(request.RequestId, request.SessionId, state.Target, request.RoundSeed,
            request.SpeciesId, request.Revision, request.OrderedPlan.ToArray(),
            request.Mode == SelectorConfirmMode.Path ? request.PathTarget : null,
            request.ExpectedOrderedPath.ToArray(), request.ExpectedCost.ToString(CultureInfo.InvariantCulture), confirm, request.StateVersion,
            executeImmediately: !confirm && request.ExecuteImmediately));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is not SelectorQuoteMessage reply || _snapshot is not { } state ||
            reply.SessionId != state.SessionId || reply.Target != state.Target)
            return;

        var error = reply.Error switch
        {
            "None" or "Committed" => null,
            "LiveTrayUnsupported" => Loc.GetString("plant-selector-payment-extract-seed"),
            "InsufficientFunds" => Loc.GetString("plant-selector-payment-insufficient"),
            "QuoteChanged" or "StaleRevision" or "StaleRound" or "StaleSpecies" => Loc.GetString("plant-selector-window-changed-quote"),
            "PaymentUnavailable" => Loc.GetString("plant-selector-payment-unavailable"),
            _ => Loc.GetString("plant-selector-window-rejected"),
        };
        if (reply.Confirmation)
        {
            if (!reply.Committed)
                _window?.RejectPurchase(reply.RequestId, error);
            // Success comes through new authoritative state/revision, never a local debit.
            return;
        }

        if (!BigInteger.TryParse(reply.Cost, NumberStyles.None, CultureInfo.InvariantCulture, out var cost))
        {
            _window?.RejectPurchase(reply.RequestId, Loc.GetString("plant-selector-window-rejected"));
            return;
        }
        _window?.SetAuthorityQuote(new SelectorQuoteResponse(reply.RequestId, reply.SessionId,
            reply.Target.ToString(), reply.Revision, reply.RoundSeed, reply.SpeciesId, reply.Accepted,
            null, reply.Steps.Select(step => step.NodeId).ToArray(), cost,
            error));
    }
}
