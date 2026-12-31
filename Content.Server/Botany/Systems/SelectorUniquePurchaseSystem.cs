using Content.Shared.Botany.Components;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.Containers;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantSelectorAtomicPurchaseSystem
{
    [Dependency] private PlantSelectorMapSystem _uniqueMaps = default!;
    [Dependency] private SharedSolutionContainerSystem _uniqueSolutions = default!;
    [Dependency] private SharedContainerSystem _uniqueContainers = default!;

    // Reserved native solution on the actual module. No live module declares it yet.
    private const string UniqueSolution = "selectorUniqueResources";

    private SelectorUniqueQuote? ReadUnique(EntityUid specimen, SelectorPurchaseRequest request)
        => _purchase.TryReadView(specimen, out var view, out _) ? _uniqueMaps.QuoteUnique(view, request) : null;

    // Display the first real deficit from the server quote, without reserving or debiting.
    internal (string Reagent, Content.Shared.FixedPoint.FixedPoint2 Amount)? ReadUniqueShortage(
        SelectorPaymentContext context, SelectorPurchaseRequest request)
    {
        if (ReadUnique(context.Specimen, request) is not { } quote ||
            !_uniqueSolutions.TryGetSolution(context.Module, UniqueSolution, out _, out var stock))
            return null;
        foreach (var (id, cents) in quote.CostCents)
        {
            var needed = Content.Shared.FixedPoint.FixedPoint2.FromCents(cents)
                - stock.GetTotalPrototypeQuantity(id);
            if (needed > Content.Shared.FixedPoint.FixedPoint2.Zero)
                return (id, needed);
        }
        return null;
    }

    // Server-only entry points. Caller owns the pending ticket and checks its exact BUI session.
    internal SelectorUniqueTicket? QuoteUnique(SelectorPaymentContext context, SelectorPurchaseRequest request,
        Func<SelectorPaymentContext,bool> sessionValid)
    {
        if (!_net.IsServer || context.Source != context.Module || !sessionValid(context) ||
            !IsLive(context.Module) || !HasComp<PlantSelectorModuleComponent>(context.Module) ||
            !_uniqueSolutions.TryGetSolution(context.Module, UniqueSolution, out var entity, out _) ||
            !sessionValid(context))
            return null;
        return SelectorUniqueTicket.Issue(context, ReadUnique(context.Specimen, request), entity.Value.Comp, () => sessionValid(context));
    }

    internal SelectorAtomicStatus ExecuteUnique(SelectorUniqueTicket ticket, Func<SelectorPaymentContext,bool> sessionValid,
        PlantSelectorTransitionSystem freshSeeds, string? synthesisReagent = null)
    {
        var context = ticket.Context;
        if (!_net.IsServer || !_busy.Add(context.Specimen))
        {
            ticket.Consume();
            return SelectorAtomicStatus.Busy;
        }
        try
        {
            var quote = ticket.Quote;
            var request = new SelectorPurchaseRequest(quote.Identity, [quote.Node], null);
            Entity<SolutionComponent>? paidSource = null;
            SelectorUniqueDebit? Reserve()
            {
                if (!_uniqueSolutions.TryGetSolution(context.Module, UniqueSolution, out var source, out _) ||
                    !ReferenceEquals(source.Value.Comp, ticket.Source))
                    return null;
                var (uid, comp) = source.Value;
                bool Bound() => IsLive(uid) && IsLive(context.Module) && HasComp<PlantSelectorModuleComponent>(context.Module) &&
                    TryComp<SolutionComponent>(uid, out var current) && ReferenceEquals(comp, current) &&
                    _uniqueContainers.TryGetContainer(context.Module, "solution@" + UniqueSolution, out var raw) &&
                    raw is ContainerSlot slot && slot.ContainedEntity == uid;
                paidSource = source;
                return SelectorUniqueDebit.Prepare(comp, quote, Bound);
            }
            var status = ticket.Execute(() => sessionValid(context), () => ReadUnique(context.Specimen, request),
                () => Stage(context.Specimen, quote.Identity, new PurchaseQuote(true, PurchaseError.None, 0,
                    [new(quote.Node, 0)], [quote.Node], null), freshSeeds, null, synthesisReagent), Reserve);
            if (status == SelectorAtomicStatus.Committed)
            {
                freshSeeds.PublishCompleted();
                _uniqueSolutions.UpdateChemicals(paidSource!.Value, needsReactionsProcessing: false);
            }
            return status;
        }
        finally
        {
            _busy.Remove(context.Specimen);
        }
    }
}
