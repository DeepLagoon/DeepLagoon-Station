using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Threading;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

/// <summary>All IDs resolved by the server, never supplied as payment IDs by the client.</summary>
public readonly record struct SelectorPaymentContext(
    EntityUid Actor, EntityUid Host, EntityUid Module, EntityUid Specimen, EntityUid Source);

/// <summary>
/// Future concrete payment adapter must reserve the exact amount of real spendable reagent
/// into a reversible escrow. False (or an exception) must leave no debit. No virtual balance.
/// TryReserveExact may run engine events; the caller revalidates the session and sample afterwards.
/// </summary>
public interface ISelectorAtomicPaymentPort : ISelectorPurchasePayment
{
    bool TryReserveExact(SelectorPaymentContext context, BigInteger units,
        [NotNullWhen(true)] out ISelectorDebitReservation? reservation);
}

/// <summary>
/// Physical escrow returned by a real adapter. Dispose before successful TrySeal must refund
/// the exact held amount, even on target/session failure. TrySeal is synchronous and must not
/// invoke game events, throw, or partially commit. False leaves the reservation refundable;
/// true consumes the full exact amount once. Dispose after seal is a no-op.
/// </summary>
public interface ISelectorDebitReservation : IDisposable
{
    EntityUid PaymentSource { get; }
    BigInteger ReservedUnits { get; }
    bool IsCurrent { get; }
    bool TrySeal();
}

/// <summary>
/// Preparation may allocate hidden candidate entities. IsCurrent and TryApply must avoid
/// engine callbacks; TryApply is reversible and must return false without a visible partial swap.
/// Dispose rolls back (unless sealed) and schedules any cleanup outside the transaction.
/// Seal is a no-throw logical finalization, with notifications/deletions deferred outside the transaction.
/// </summary>
internal interface ISelectorStagedMutation : IDisposable
{
    bool IsCurrent();
    bool TryApply();
    void Seal();
}

internal interface ISelectorTransitionStager
{
    bool TryStage(SelectorPurchaseView view, string targetSpeciesId, out ISelectorStagedMutation? staged);
}

internal interface ISelectorFreshSeedStager
{
    bool TryStageFreshSeedSnapshot(SelectorPurchaseView view, out EntityUid candidate, out ISelectorStagedMutation? staged);
}

internal enum SelectorAtomicStatus
{
    Committed, InvalidIntent, SessionInvalid, AlreadyConsumed, Busy, QuoteRejected, QuoteChanged,
    StageUnavailable, TransitionUnsupported, StageChanged, PaymentUnavailable, ReservationMismatch,
    ApplyFailed, DebitSealFailed
}

internal sealed record SelectorAtomicResult(SelectorAtomicStatus Status, SelectorPurchasePreparation? Quote = null)
{
    public bool Committed => Status == SelectorAtomicStatus.Committed;
}

/// <summary>A one-use server-owned ticket; not a network receipt or a transferable authorization token.</summary>
internal sealed class SelectorAtomicTicket
{
    public string SessionId { get; }
    public long RequestId { get; }
    public SelectorPaymentContext Context { get; }
    public SelectorPurchaseRequest Request { get; }
    public BigInteger Cost { get; }
    public IReadOnlyList<string> Path { get; }
    public IReadOnlyList<string> NewOwned { get; }
    public string? TargetSpeciesId { get; }
    public ISelectorAtomicPaymentPort Payment { get; }
    private int _consumed;

    private SelectorAtomicTicket(string sessionId, long requestId, SelectorPaymentContext context,
        SelectorPurchaseRequest request, PurchaseQuote quote, ISelectorAtomicPaymentPort payment)
    {
        SessionId = sessionId;
        RequestId = requestId;
        Context = context;
        Request = request with { OrderedPlan = Array.AsReadOnly(request.OrderedPlan.ToArray()) };
        Cost = quote.Cost;
        Path = Array.AsReadOnly(quote.Steps.Select(step => step.NodeId).ToArray());
        NewOwned = Array.AsReadOnly(quote.NewOwned.ToArray());
        TargetSpeciesId = quote.TargetSpeciesId;
        Payment = payment;
    }

    /// <summary>Issue only from current, access-checked server preflight with real payment reader.</summary>
    internal static SelectorAtomicTicket? TryCreate(string sessionId, long requestId, SelectorPaymentContext context,
        SelectorPurchaseRequest request, SelectorPurchasePreparation preparation, BigInteger expectedCost,
        IReadOnlyList<string> expectedPath, ISelectorAtomicPaymentPort payment)
    {
        if (string.IsNullOrEmpty(sessionId) || requestId <= 0 || !preparation.Ready ||
            preparation.Quote is not { Accepted: true } quote || quote.Cost <= 0 ||
            quote.Cost != expectedCost || !expectedPath.SequenceEqual(quote.Steps.Select(step => step.NodeId),
                StringComparer.Ordinal) || quote.TargetSpeciesId != null && quote.NewOwned.Count != 0)
            return null;

        return new(sessionId, requestId, context, request, quote, payment);
    }

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;

    internal bool Matches(PurchaseQuote? quote) => quote is { Accepted: true } && quote.Cost == Cost &&
        quote.TargetSpeciesId == TargetSpeciesId && Path.SequenceEqual(quote.Steps.Select(step => step.NodeId),
            StringComparer.Ordinal) && NewOwned.SequenceEqual(quote.NewOwned, StringComparer.Ordinal);
}

/// <summary>Deterministic transaction ordering, separate from the ECS/game-specific staging code.</summary>
internal static class SelectorAtomicCoordinator
{
    internal static SelectorAtomicStatus ApplyAndSeal(ISelectorStagedMutation mutation, Func<bool> sealDebit)
    {
        if (!mutation.TryApply())
            return SelectorAtomicStatus.ApplyFailed;
        if (!sealDebit())
            return SelectorAtomicStatus.DebitSealFailed;
        mutation.Seal();
        return SelectorAtomicStatus.Committed;
    }

    internal static SelectorAtomicResult Execute(SelectorAtomicTicket ticket, Func<bool> sessionValid,
        Func<SelectorPurchasePreparation> revalidateAffordable,
        Func<SelectorPurchasePreparation> revalidateReservedRequirements,
        Func<PurchaseQuote, ISelectorStagedMutation?> stage)
    {
        if (!ticket.TryConsume())
            return new(SelectorAtomicStatus.AlreadyConsumed);
        if (!sessionValid())
            return new(SelectorAtomicStatus.SessionInvalid);

        var initial = revalidateAffordable();
        if (!initial.Ready)
            return new(SelectorAtomicStatus.QuoteRejected, initial);
        if (!ticket.Matches(initial.Quote))
            return new(SelectorAtomicStatus.QuoteChanged, initial);

        // Allocate/validate candidates before reserving reagent. No selected nodes are published.
        var mutation = stage(initial.Quote!);
        if (mutation == null)
            return new(ticket.TargetSpeciesId != null ? SelectorAtomicStatus.TransitionUnsupported
                : SelectorAtomicStatus.StageUnavailable, initial);

        ISelectorDebitReservation? escrow = null;
        try
        {
            if (!sessionValid())
                return new(SelectorAtomicStatus.SessionInvalid);
            if (!mutation.IsCurrent())
                return new(SelectorAtomicStatus.StageChanged);

            var afterStage = revalidateAffordable();
            if (!afterStage.Ready)
                return new(SelectorAtomicStatus.QuoteRejected, afterStage);
            if (!ticket.Matches(afterStage.Quote))
                return new(SelectorAtomicStatus.QuoteChanged, afterStage);

            if (!sessionValid())
                return new(SelectorAtomicStatus.SessionInvalid);
            if (!mutation.IsCurrent())
                return new(SelectorAtomicStatus.StageChanged);

            if (!ticket.Payment.TryReserveExact(ticket.Context, ticket.Cost, out escrow))
                return new(SelectorAtomicStatus.PaymentUnavailable);
            if (escrow == null || escrow.PaymentSource != ticket.Context.Source ||
                escrow.ReservedUnits != ticket.Cost || !escrow.IsCurrent)
                return new(SelectorAtomicStatus.ReservationMismatch);

            // The held amount has been removed from spendable funds. Check actual ownership,
            // current map/revision/route again using requirements, not a fictional free balance.
            if (!sessionValid())
                return new(SelectorAtomicStatus.SessionInvalid);
            if (!mutation.IsCurrent())
                return new(SelectorAtomicStatus.StageChanged);

            var reserved = revalidateReservedRequirements();
            if (!reserved.Ready)
                return new(SelectorAtomicStatus.QuoteRejected, reserved);
            if (!ticket.Matches(reserved.Quote))
                return new(SelectorAtomicStatus.QuoteChanged, reserved);
            if (!escrow.IsCurrent || !sessionValid() || !mutation.IsCurrent())
                return new(SelectorAtomicStatus.StageChanged);

            // From here no game callbacks. Apply is reversible until escrow seal succeeds.
            var status = ApplyAndSeal(mutation, escrow.TrySeal);
            return new(status, status == SelectorAtomicStatus.Committed ? reserved : null);
        }
        finally
        {
            // Logical rollback before refund; both are contractually no-throw.
            try { mutation.Dispose(); }
            finally { escrow?.Dispose(); }
        }
    }
}
