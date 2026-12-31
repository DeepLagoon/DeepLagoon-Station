using System.Linq;
using System.Threading;
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;

namespace Content.Server.Botany.Systems;

/// <summary>Optimistic reservation on the simulation thread. Prepare the entire debit on a private
/// solution. A failed compare-and-swap discards that copy, including all intermediate removals.</summary>
internal sealed class SelectorUniqueDebit
{
    private readonly SolutionComponent _source;
    private readonly Solution _original;
    private readonly Solution _snapshot;
    private readonly Solution _paid;
    private readonly Func<bool> _stillBound;
    private bool _sealed;

    private SelectorUniqueDebit(SolutionComponent source, Solution original, Solution snapshot,
        Solution paid, Func<bool> stillBound)
    {
        _source = source;
        _original = original;
        _snapshot = snapshot;
        _paid = paid;
        _stillBound = stillBound;
    }

    internal static SelectorUniqueDebit? Prepare(SolutionComponent source, SelectorUniqueQuote quote, Func<bool> stillBound)
    {
        var original = source.Solution;
        if (original.Volume.Value < 0 || original.Volume > original.MaxVolume ||
            original.Contents.Any(r => r.Quantity.Value <= 0 || r.Reagent.Data is { Count: > 0 }) ||
            original.Contents.Select(r => r.Reagent.Prototype.Id).Distinct(StringComparer.Ordinal).Count() != original.Contents.Count ||
            original.Contents.Sum(r => (long)r.Quantity.Value) != original.Volume.Value)
            return null;

        var snapshot = original.Clone();
        var paid = snapshot.Clone();
        foreach (var (id, cents) in quote.CostCents)
        {
            var amount = FixedPoint2.FromCents(cents);
            var match = paid.Contents.FindIndex(r => r.Reagent.Prototype.Id == id);
            if (match < 0 || paid.RemoveReagent(paid.Contents[match].Reagent, amount) != amount)
                return null;
        }
        return new(source, original, snapshot, paid, stillBound);
    }

    internal bool TrySeal()
    {
        if (_sealed || !_stillBound() || !ReferenceEquals(_source.Solution, _original) ||
            _original.Volume != _snapshot.Volume || _original.MaxVolume != _snapshot.MaxVolume ||
            _original.Name != _snapshot.Name || _original.CanReact != _snapshot.CanReact ||
            _original.Temperature != _snapshot.Temperature || _original.Contents.Any(r => r.Reagent.Data is { Count: > 0 }) ||
            _original.Contents.Count != _snapshot.Contents.Count ||
            !_original.Contents.Zip(_snapshot.Contents).All(pair =>
                pair.First.Reagent.Prototype == pair.Second.Reagent.Prototype && pair.First.Quantity == pair.Second.Quantity))
            return false;
        _source.Solution = _paid;
        _sealed = true;
        return true;
    }
}

internal sealed class SelectorUniqueTicket
{
    internal readonly SelectorUniqueQuote Quote;
    internal readonly SelectorPaymentContext Context;
    internal readonly SolutionComponent Source;
    private readonly Func<bool> _issuingSession;
    private int _consumed;

    private SelectorUniqueTicket(SelectorPaymentContext context, SelectorUniqueQuote quote, SolutionComponent source, Func<bool> issuingSession)
    {
        _issuingSession = issuingSession;
        Source = source;
        Context = context;
        Quote = quote;
    }

    internal static SelectorUniqueTicket? Issue(SelectorPaymentContext context, SelectorUniqueQuote? quote,
        SolutionComponent? source, Func<bool> issuingSession) =>
        context.Module == context.Source && quote != null && source != null &&
        SelectorUniqueDebit.Prepare(source, quote, () => true) != null ? new(context, quote, source, issuingSession) : null;

    internal bool Consume() => Interlocked.Exchange(ref _consumed, 1) == 0;

    internal SelectorAtomicStatus Execute(Func<bool> sessionValid, Func<SelectorUniqueQuote?> requote,
        Func<ISelectorStagedMutation?> stage, Func<SelectorUniqueDebit?> reserve)
    {
        if (!Consume())
            return SelectorAtomicStatus.AlreadyConsumed;
        if (!_issuingSession() || !sessionValid() || requote() != Quote)
            return SelectorAtomicStatus.QuoteChanged;
        using var mutation = stage();
        if (mutation == null || !_issuingSession() || !sessionValid() || requote() != Quote || !mutation.IsCurrent())
            return SelectorAtomicStatus.StageChanged;
        var debit = reserve();
        if (debit == null)
            return SelectorAtomicStatus.PaymentUnavailable;
        if (!_issuingSession() || !sessionValid() || requote() != Quote || !mutation.IsCurrent())
            return SelectorAtomicStatus.StageChanged;
        return SelectorAtomicCoordinator.ApplyAndSeal(mutation, debit.TrySeal);
    }
}
