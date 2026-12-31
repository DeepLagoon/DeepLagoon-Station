using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._NF.Market.Components;
using Content.Shared._DeepLagoon.Economy;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Audio.Systems;

namespace Content.Server._DeepLagoon.Economy;

public sealed partial class PlayerTradeSystem
{
    [Dependency] private SharedAudioSystem _tradeAudio = default!;
    private readonly Dictionary<Guid, Work> _automaticDeliveries = new();
    private readonly Queue<Guid> _deliveryQueue = new();
    private TimeSpan _nextDelivery;
    private bool UsesTelepad(EntityUid console) => TryComp<MarketConsoleComponent>(console, out var market) && market.TelepadDelivery;

    private async Task RejectUnissuedDelivery(Work work, Exception error)
    {
        Log.Warning($"Market delivery {work.Delivery} stopped before issuance confirmation ({Content.Server._DeepLagoon.Diagnostics.ExceptionDiagnostics.Describe(error)}).");
        if (work.DeliveryLeaseStarted)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if (!work.DeliveryConfirmationStarted && error.Message is not ("telepad_unavailable" or "telepad_busy" or
                    "delivery_busy" or "delivery_missing" or "character_missing" or "round_closed"))
                    await _db.ReturnUnpublishedTradeAsync(work.Session.UserId.UserId, work.Access.Profile,
                        work.Delivery, work.Lease, null, timeout.Token).WaitAsync(timeout.Token);
                else
                    await _db.ReleaseTradeDeliveryLeaseAsync(work.Session.UserId.UserId, work.Access.Profile,
                        work.Delivery, work.Lease, timeout.Token).WaitAsync(timeout.Token);
            }
            catch (Exception e)
            {
                // Only this lease can be released. If the DB is unavailable it expires normally;
                // the item remains durable and no bank/market lock needs to wait for that expiry.
                Log.Warning($"Market delivery {work.Delivery} lease release awaits expiry ({Content.Server._DeepLagoon.Diagnostics.ExceptionDiagnostics.Describe(e)}).");
            }
        }
        try { Restore(work); }
        finally { Finish(work); }
        Status(work.Session, work.Access.Console, IsRejection(error) ? error.Message : "invalid_snapshot");
    }

    private bool ShipmentIntact(Work work, EntityUid root)
    {
        if (work.Recovery is not { } graph || graph.Assets.Length != work.Entities.Length)
            return false;
        for (var i = 0; i < work.Entities.Length; i++)
        {
            var uid = work.Entities[i];
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                !TryComp<RecoveryIdentityComponent>(uid, out var identity) || identity.Identity != graph.Assets[i].Identity ||
                uid != root && (!TryComp<RecoveryIdentityComponent>(Transform(uid).ParentUid, out var parent) ||
                                parent.Identity != graph.Assets[i].Parent))
                return false;
        }
        return true;
    }

    private bool TryPublishShipment(Work work, EntityUid root)
    {
        if (!_allowNewTradeCycle || work.Cycle != _tradeCycle || work.Recovery?.Run != _recovery.RunIdentity ||
            work.Escrow is not { } escrow || TerminatingOrDeleted(escrow) ||
            !ShipmentIntact(work, root) ||
            !_containers.TryGetContainingContainer(root, out var container) || container.Owner != escrow)
            return false;

        var target = work.ToTelepad ? work.ReceivingPad : work.Session.AttachedEntity;
        if (target is not { } destination || TerminatingOrDeleted(destination) || EntityManager.IsQueuedForDeletion(destination) ||
            work.ToTelepad && !_cargo.ValidMarketArrival(destination, work.Lease))
            return false;
        var coordinates = Transform(destination).Coordinates;
        if (!coordinates.IsValid(EntityManager) || Transform(destination).MapID == MapId.Nullspace)
            return false;

        // Removal can raise arbitrary gameplay events. Move directly to the destination,
        // never via nullspace. From this point on the item could already be visible.
        work.PublicationStarted = true;
        if (!_containers.Remove(root, container, force: true, destination: coordinates) ||
            !ShipmentIntact(work, root) ||
            Transform(root).Coordinates != coordinates)
            throw new InvalidOperationException("market_publication_uncertain");
        work.Issued = true;
        _recovery.AcceptExternalDelivery(work.Recovery, work.Entities);
        foreach (var uid in work.Entities)
            _recovery.ExternalDeliveryPublished(uid);
        return true;
    }

    private async Task ReturnUnpublished(Work work)
    {
        // Missing entities never left our private container through this work. If the
        // root has escaped, its current owner is unknown: leave both it and the receipt alone.
        if (work.PublicationStarted || work.Issued || work.Entities.Any(uid =>
                !TerminatingOrDeleted(uid) && Transform(uid).MapID != MapId.Nullspace) ||
            work.Root is { } root && Exists(root) &&
            (!_containers.TryGetContainingContainer(root, out var holding) || holding.Owner != work.Escrow))
        {
            HoldForReview(work, new InvalidOperationException("market_escrow_changed"));
            return;
        }
        try
        {
            ReleaseDeliveryPad(work, false);
            await _db.ReturnUnpublishedTradeAsync(work.Session.UserId.UserId, work.Access.Profile, work.Delivery,
                work.Lease, work.Recovery);
        }
        catch (Exception e)
        {
            HoldForReview(work, e);
            return;
        }
        Finish(work);
        Log.Warning($"Market delivery {work.Delivery} returned to manual collection before publication.");
        Status(work.Session, work.Access.Console, "delivery_unavailable");
    }

    private void HoldForReview(Work work, Exception error)
    {
        // The durable handoff is not a new order. Never issue, charge or refund here.
        Finish(work);
        Log.Warning($"Market delivery {work.Delivery} requires reconciliation ({error.GetType().Name}).");
        Status(work.Session, work.Access.Console, "delivery_review");
    }

    private void PurchaseSound(EntityUid console)
    {
        if (TryComp<MarketConsoleComponent>(console, out var market))
            _tradeAudio.PlayPvs(market.SuccessSound, console, AudioParams.Default.WithMaxDistance(5f));
    }
    private void TelepadErrorSound(EntityUid console)
    {
        if (TryComp<MarketConsoleComponent>(console, out var market))
            _tradeAudio.PlayPvs(market.ErrorSound, console, AudioParams.Default.WithMaxDistance(5f));
    }
    private bool ReserveDeliveryPad(Work work)
    {
        var requireEmpty = work.Query.Action == TradeAction.Claim;
        if (work.ReceivingPad is { } current && _cargo.ValidMarketTelepad(work.Access.Console, current, work.Lease) &&
            (!requireEmpty || _cargo.MarketTelepadClear(current))) return true;
        ReleaseDeliveryPad(work, false);
        if (!_cargo.TryReserveMarketTelepad(work.Access.Console, work.Lease, out var pad, requireEmpty)) return false;
        work.ReceivingPad = pad; return true;
    }
    private void ReleaseDeliveryPad(Work work, bool delivered)
    {
        if (work.ReceivingPad is not { } pad) return;
        _cargo.ReleaseMarketTelepad(pad, work.Lease, delivered);
        work.ReceivingPad = null;
    }

    private bool DropClosedDelivery(Work work)
    {
        if (work.Delivery == Guid.Empty || work.DeliveryConfirmationStarted || _allowNewTradeCycle && work.Cycle == _tradeCycle)
            return false;

        if (!work.Issued)
        {
            TraceRejected(work, "торги закрыты до выдачи");
            Restore(work);
        }
        Finish(work);
        return true;
    }

    private void QueueDeliveries(Work purchase)
    {
        foreach (var delivery in purchase.PurchasedDeliveries)
        {
            if (_automaticDeliveries.ContainsKey(delivery)) continue;
            var shipment = new Work { Session = purchase.Session, Access = purchase.Access, Delivery = delivery, Lease = Guid.NewGuid(),
                Actor = purchase.Actor, Link = purchase.Link,
                Automatic = true, ToTelepad = true, Cycle = purchase.Cycle, Query = purchase.Query, Apply = () => System.Threading.Tasks.Task.CompletedTask };
            shipment.Apply = () => Claim(shipment);
            _automaticDeliveries.Add(delivery, shipment); _deliveryQueue.Enqueue(delivery);
        }
        purchase.PurchasedDeliveries = [];
    }
    private void UpdateDeliveries()
    {
        if (_timing.RealTime < _nextDelivery) return;
        _nextDelivery = _timing.RealTime + TimeSpan.FromMilliseconds(100);
        // One deserialization per update, round-robin across pads; an unpowered order cannot block other consoles.
        var candidates = Math.Min(8, _deliveryQueue.Count);
        for (var i = 0; i < candidates && _deliveryQueue.TryDequeue(out var id); i++)
        {
            if (!_automaticDeliveries.TryGetValue(id, out var work)) continue;
            if (!work.Busy && DropClosedDelivery(work)) continue;
            if (!work.Busy && !work.DeliveryConfirmationStarted && !Exists(work.Access.Console))
            { Restore(work); Finish(work); continue; }
            _deliveryQueue.Enqueue(id);
            if (work.Busy || _timing.RealTime < work.RetryDeliveryAt ||
                !work.DeliveryConfirmationStarted && work.ToTelepad && !ReserveDeliveryPad(work)) continue;
            _ = Process(work); break;
        }
    }
}
