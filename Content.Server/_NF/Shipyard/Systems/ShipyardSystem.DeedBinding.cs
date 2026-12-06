using Content.Server.Shuttles.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Components;
using Robust.Shared.Map.Components;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    /// <summary>
    /// Replaces this shuttle's ID-card deeds without transferring account or parking ownership.
    /// </summary>
    public bool TryRebindShuttleDeed(EntityUid card, EntityUid shuttle, out int removedCards, out string error)
    {
        removedCards = 0;
        error = string.Empty;
        if (TerminatingOrDeleted(card) || !TryComp<IdCardComponent>(card, out var id))
        {
            error = "Указанная ID-карта не существует или сущность не является ID-картой.";
            return false;
        }

        if (TerminatingOrDeleted(shuttle) || !HasComp<MapGridComponent>(shuttle) || !HasComp<ShuttleComponent>(shuttle))
        {
            error = "Указанный шаттл не существует или сущность не является гридом шаттла.";
            return false;
        }

        if (!TryComp<ShuttleDeedComponent>(shuttle, out var shipDeed) || shipDeed.ShuttleUid != shuttle)
        {
            error = "У шаттла нет корректного основного ShuttleDeed. Изменений нет.";
            return false;
        }

        // Include paused maps, and finish enumeration before removing any components.
        var remove = new List<EntityUid>();
        var retained = new List<(EntityUid Uid, ShuttleDeedComponent Deed)>();
        var query = AllEntityQuery<ShuttleDeedComponent>();
        while (query.MoveNext(out var uid, out var deed))
        {
            if (TerminatingOrDeleted(uid) || deed.ShuttleUid != shuttle || uid == card)
                continue;

            if (HasComp<IdCardComponent>(uid))
                remove.Add(uid);
            else
                retained.Add((uid, deed));
        }

        var ownerName = id.FullName ?? Name(card);
        var cardDeed = EnsureComp<ShuttleDeedComponent>(card);
        cardDeed.ShuttleUid = shuttle;
        cardDeed.ShuttleName = shipDeed.ShuttleName;
        cardDeed.ShuttleNameSuffix = shipDeed.ShuttleNameSuffix;
        cardDeed.ShuttleOwner = ownerName;
        cardDeed.PurchasedWithVoucher = shipDeed.PurchasedWithVoucher;
        cardDeed.PurchaseVoucherUid = shipDeed.PurchaseVoucherUid;
        cardDeed.DeedHolder = card;
        Dirty(card, cardDeed);

        // Locks also accept indirect DeedHolder references, including the grid's deed.
        foreach (var (uid, deed) in retained)
        {
            deed.DeedHolder = card;
            deed.ShuttleOwner = ownerName;
            Dirty(uid, deed);
        }

        foreach (var uid in remove)
            RemComp<ShuttleDeedComponent>(uid);

        removedCards = remove.Count;
        return true;
    }
}
