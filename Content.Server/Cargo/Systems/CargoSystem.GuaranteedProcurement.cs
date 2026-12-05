using System.Linq;
using Content.Server._DeepLagoon.Procurement;
using Content.Server._Mono.Store.Components;
using Content.Shared._Mono.ItemTax.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;

namespace Content.Server.Cargo.Systems;

public sealed partial class CargoSystem
{
    private bool IsGuaranteedPalletLoot(EntityUid entity) => HasComp<GuaranteedProcurementComponent>(entity) &&
        // The curated loot is made of leaf objects. Never include an unpriced payload in a guaranteed sale.
        (!TryComp<ContainerManagerComponent>(entity, out var manager) ||
         manager.Containers.Values.All(container => container.ContainedEntities.Count == 0));

    private long GuaranteedRootOverhead(HashSet<EntityUid> roots, HashSet<EntityUid> guaranteed,
        List<ProcurementRoot> quotes)
    {
        double taxes = 0;
        long injections = 0;
        foreach (var quote in quotes)
        {
            var entity = new EntityUid(quote.Entity);
            if (!roots.Contains(entity) || !guaranteed.Contains(entity)) continue;
            if (TryComp<ItemTaxComponent>(entity, out var tax))
                taxes += tax.TaxAccounts.Values.Where(value => value > 0).Sum(value => quote.BaseAppraisal * value);
            if (TryComp<CurrencyInjectionOnSellComponent>(entity, out var injection))
                injections += injection.Amount.Values.Where(value => value.Double() > 0).Sum(value => (long)Math.Ceiling(value.Double()));
        }
        return (long)taxes + injections;
    }

    private void RestoreProcurementRoot(EntityUid root, Dictionary<EntityUid, EntityCoordinates> positions,
        Dictionary<EntityUid, BaseContainer> originalContainers)
    {
        if (!Exists(root)) return;
        if (originalContainers.TryGetValue(root, out var original) &&
            _container.TryGetContainingContainer((root, null, null), out var current) && current == original) return;
        _container.TryRemoveFromContainer(root, force: true);
        if (original != null && !TerminatingOrDeleted(original.Owner) &&
            _container.TryGetContainer(original.Owner, original.ID, out var available) && available == original &&
            _container.Insert(root, original)) return;
        if (Exists(positions[root].EntityId)) _transformSystem.SetCoordinates(root, positions[root]);
    }
}
