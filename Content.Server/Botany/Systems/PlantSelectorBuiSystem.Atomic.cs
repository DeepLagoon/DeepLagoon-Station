using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Shared.Botany;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantSelectorBuiSystem
{
    [Dependency] private PlantSelectorAtomicPurchaseSystem _atomic = default!;

    // Trusted BUI integration: the payment source is the exact module bound to this session.

    /// <summary>
    /// Issue a server-side pending transaction only after an actual payment adapter
    /// resolved the real source. The UI gets the recomputed quote, not a transferable receipt.
    /// </summary>
    internal bool TryIssueAtomicQuote(EntityUid host, SelectorPlanMessage msg, EntityUid actualPaymentSource,
        ISelectorAtomicPaymentPort payment, out SelectorPurchasePreparation? proposal, out string? failureReason)
    {
        proposal = null;
        failureReason = null;
        if (msg.Confirm || !_sessions.TryGetValue(host, out var s) || !SessionMatches(s, msg) ||
            msg.RequestId <= s.LastRequestId || actualPaymentSource != s.Module || !IsLive(actualPaymentSource))
            return false;

        s.LastRequestId = msg.RequestId;
        s.PendingAtomicPurchase?.TryConsume();
        s.PendingAtomicPurchase = null;
        s.PendingAtomicBaseline = null;
        if (msg.ExecuteImmediately && (msg.OrderedPlan == null ||
            msg.ExpectedOrderedPath == null || msg.OrderedPlan.Length == 0 || msg.OrderedPlan.Length != msg.ExpectedOrderedPath.Length))
        {
            failureReason = SelectorAtomicStatus.InvalidIntent.ToString();
            return false;
        }
        if (msg.StateVersion != s.Version)
        {
            failureReason = SelectorAtomicStatus.QuoteChanged.ToString();
            return false;
        }
        var request = new SelectorPurchaseRequest(new SelectorPurchaseIdentity(msg.RoundSeed, msg.SpeciesId,
            msg.Revision), msg.OrderedPlan, msg.PathTarget);
        proposal = _purchase.PrepareCommit(s.Target, actualPaymentSource, request, payment);
        if (!proposal.Ready || !SessionMatches(s, msg) || s.LastRequestId != msg.RequestId ||
            !TryExpected(msg, out var cost) || msg.ExpectedOrderedPath is not { } path)
            return false;

        // PrepareCommit bounded the plan against the authoritative map before comparison.
        if (msg.ExecuteImmediately && !msg.OrderedPlan.SequenceEqual(path, StringComparer.Ordinal))
        {
            failureReason = SelectorAtomicStatus.InvalidIntent.ToString();
            return false;
        }

        if (proposal.Quote?.TargetSpeciesId is { } target)
        {
            if (!_purchase.TryReadView(s.Target, out var liveView, out _))
                return false;
            var transitionError = _transition.Preflight(liveView, target);
            if (transitionError != SelectorSpeciesPreflightError.None)
            {
                failureReason = transitionError.ToString();
                return false;
            }
        }

        if (!TryRead(s, out var currentView, out var baseline) ||
            currentView.Identity != request.Expected || !BaselineMatches(s.Baseline, baseline) ||
            msg.StateVersion != s.Version)
        {
            failureReason = SelectorAtomicStatus.QuoteChanged.ToString();
            return false;
        }

        var context = new SelectorPaymentContext(s.Actor, s.Host, s.Module, s.Target, actualPaymentSource);
        var ticket = SelectorAtomicTicket.TryCreate(s.Id, msg.RequestId, context, request, proposal, cost, path, payment);
        s.PendingAtomicPurchase = ticket;
        s.PendingAtomicBaseline = ticket != null ? baseline : null;
        s.PendingAtomicVersion = s.Version;
        return ticket != null;
    }

    /// <summary>
    /// Confirm only the exact pending quote. Consume it before any state/payment work.
    /// A replay (same request ID) cannot charge again, even if the first attempt failed.
    /// Only OnPlan on the bound game UI calls this method.
    /// </summary>
    internal SelectorAtomicResult ConfirmAtomicQuote(EntityUid host, SelectorPlanMessage msg,
        ISelectorFreshSeedStager? freshSeeds = null, ISelectorTransitionStager? transitions = null, bool immediate = false)
    {
        if (!_sessions.TryGetValue(host, out var s) || s.PendingAtomicPurchase is not { } ticket ||
            ticket.RequestId != msg.RequestId || !SessionMatches(s, msg))
            return new(SelectorAtomicStatus.InvalidIntent);

        s.PendingAtomicPurchase = null;
        var quotedBaseline = s.PendingAtomicBaseline;
        s.PendingAtomicBaseline = null;
        if (msg.Confirm == immediate || msg.ExecuteImmediately != immediate ||
            s.LastRequestId != ticket.RequestId || ticket.SessionId != s.Id ||
            msg.StateVersion != s.Version || msg.StateVersion != s.PendingAtomicVersion ||
            quotedBaseline == null ||
            ticket.Context.Actor != s.Actor || ticket.Context.Host != s.Host || ticket.Context.Module != s.Module ||
            ticket.Context.Specimen != s.Target || ticket.Context.Source != s.Module || !TryExpected(msg, out var cost) || cost != ticket.Cost ||
            msg.ExpectedOrderedPath is not { } expectedPath || !ticket.Path.SequenceEqual(expectedPath, StringComparer.Ordinal) ||
            msg.OrderedPlan is not { } plan || !ticket.Request.OrderedPlan.SequenceEqual(plan, StringComparer.Ordinal) ||
            ticket.Request.PathTarget != msg.PathTarget || ticket.Request.Expected !=
            new SelectorPurchaseIdentity(msg.RoundSeed, msg.SpeciesId, msg.Revision))
        {
            ticket.TryConsume();
            return new(SelectorAtomicStatus.InvalidIntent);
        }

        return _atomic.Execute(ticket,
            () => SessionMatches(s, msg) && s.LastRequestId == ticket.RequestId && IsLive(ticket.Context.Source) &&
                TryRead(s, out _, out var current) && BaselineMatches(quotedBaseline, current),
            freshSeeds, transitions);
    }

    private static bool BaselineMatches(GameGenomeBaseline? old, GameGenomeBaseline current) =>
        old != null && old.SpeciesId == current.SpeciesId && old.NameLocId == current.NameLocId &&
        old.Stats == current.Stats && RecipesEqual(old.Recipe, current.Recipe);

    private bool SessionMatches(ScanSession s, SelectorPlanMessage msg) =>
        _sessions.TryGetValue(s.Host, out var current) && ReferenceEquals(current, s) &&
        s.Actor == msg.Actor && s.Id == msg.SessionId && _ui.IsUiOpen(s.Host, Key, s.Actor) &&
        CanAccess(s) && GetNetEntity(s.Target) == msg.Target;

    private static bool TryExpected(SelectorPlanMessage msg, out BigInteger cost)
    {
        cost = BigInteger.Zero;
        return msg.ExpectedCost is { Length: > 0 and <= 128 } &&
            BigInteger.TryParse(msg.ExpectedCost, NumberStyles.None, CultureInfo.InvariantCulture, out cost) &&
            cost > 0;
    }
}
