using System.IO;
using System.Linq;
using Content.Server.Cargo.Components;
using Content.Server.Popups;
using Content.Shared._Crescent.Dispenser;
using Content.Shared.Examine;
using Content.Shared.Stacks;
using Content.Shared.Tag;
using Content.Shared.VendingMachines;
using Microsoft.Data.Sqlite;
using Robust.Shared.ContentPack;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.Economy;

public sealed class TradeMallQuotaSystem : EntitySystem
{
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private TagSystem _tags = default!;

    private const string BaseCargoChute = "BaseCargoChute";
    private static readonly ProtoId<TagPrototype> TradeCrate = "TradeCommodityCrate";
    private static readonly ProtoId<StackPrototype> Credit = "Credit";

    private TradeMallQuotaStore? _store;

    internal readonly record struct PurchaseReservation(Guid Player, int Day);

    private TradeMallQuotaStore Store => _store ??= new(_resources.UserData.RootDir is { } root
        ? Path.Combine(root, "trade-mall-quota.db")
        : ":memory:");

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DispenserComponent, ExaminedEvent>(OnDispenserExamined);
        SubscribeLocalEvent<VendingMachineComponent, ExaminedEvent>(OnVendorExamined);
    }

    public override void Shutdown()
    {
        _store?.Dispose();
        base.Shutdown();
    }

    private void OnDispenserExamined(EntityUid uid, DispenserComponent component, ExaminedEvent args)
    {
        if (IsCargoChute(uid))
            ShowRemaining(args);
    }

    private void OnVendorExamined(EntityUid uid, VendingMachineComponent component, ExaminedEvent args)
    {
        if (component.Inventory.Keys.Any(IsTradeCrate) ||
            component.ContrabandInventory.Keys.Any(IsTradeCrate) ||
            component.EmaggedInventory.Keys.Any(IsTradeCrate))
            ShowRemaining(args);
    }

    private void ShowRemaining(ExaminedEvent args)
    {
        if (!TryGetPlayer(args.Examiner, out var player))
            return;

        try
        {
            var day = TradeMallQuotaStore.MoscowDay(DateTimeOffset.UtcNow);
            var (purchases, sales, quotaDay) = Store.GetRemaining(player, day);
            using (args.PushGroup("trade-crate-quota"))
            {
                args.PushText(Loc.GetString("trade-mall-examine-remaining",
                    ("purchases", purchases), ("sales", sales), ("limit", TradeMallQuotaStore.DailyLimit)));
                if (quotaDay > day)
                    args.PushText(Loc.GetString("trade-mall-examine-reset-date",
                        ("date", DateOnly.FromDayNumber(quotaDay + 1).ToString("dd.MM.yyyy"))));
                else
                    args.PushText(Loc.GetString("trade-mall-examine-reset"));
                if (sales == 0)
                    args.PushText(Loc.GetString("trade-mall-examine-crafted-only"));
            }
        }
        catch (SqliteException ex)
        {
            Log.Error($"Could not read trade crate quotas: {ex}");
            args.PushText(Loc.GetString("trade-mall-quota-unavailable"));
        }
    }

    internal bool TryReservePurchase(EntityUid vendor, EntityUid buyer, EntityPrototype prototype, out PurchaseReservation? reservation)
    {
        reservation = null;
        if (!IsTradeCrate(prototype))
            return true;

        if (TerminatingOrDeleted(vendor) || EntityManager.IsQueuedForDeletion(vendor) ||
            !TryGetPlayer(buyer, out var player))
            return Unavailable(vendor, buyer);

        var day = TradeMallQuotaStore.MoscowDay(DateTimeOffset.UtcNow);
        try
        {
            if (Store.ReservePurchase(player, day) is { } reservedDay)
            {
                reservation = new PurchaseReservation(player, reservedDay);
                return true;
            }
        }
        catch (SqliteException ex)
        {
            Log.Error($"Could not reserve a trade crate purchase: {ex}");
            return Unavailable(vendor, buyer);
        }

        _popup.PopupEntity(Loc.GetString("trade-mall-purchase-limit", ("limit", TradeMallQuotaStore.DailyLimit)), vendor, buyer);
        return false;
    }

    internal void CancelPurchase(PurchaseReservation? reservation)
    {
        if (reservation is not { } purchase)
            return;

        try
        {
            Store.CancelPurchase(purchase.Player, purchase.Day);
        }
        catch (SqliteException ex)
        {
            Log.Error($"Could not release the trade crate purchase reservation for {purchase.Player}: {ex}");
        }
    }

    internal bool TrySell(EntityUid chute, EntityUid seller, EntityUid crate, EntityPrototype prototype, string cashId, out int? tradePayout)
    {
        tradePayout = null;
        if (!IsTradeCrate(prototype) || !IsCargoChute(chute))
            return true;

        if (TerminatingOrDeleted(chute) || EntityManager.IsQueuedForDeletion(chute) ||
            TerminatingOrDeleted(crate) || EntityManager.IsQueuedForDeletion(crate))
            return false;

        if (!TryGetPlayer(seller, out var player))
            return Unavailable(chute, seller);

        if (!_prototypes.TryIndex<EntityPrototype>(cashId, out var payout) ||
            !payout.TryGetComponent<StackComponent>(out var cash, EntityManager.ComponentFactory) ||
            cash.StackTypeId != Credit || cash.Count <= 0)
        {
            Log.Error($"Invalid cargo chute cash payout prototype: {cashId}");
            return Unavailable(chute, seller);
        }

        long? saleNumber;
        try
        {
            var day = TradeMallQuotaStore.MoscowDay(DateTimeOffset.UtcNow);
            saleNumber = Store.RecordSale(player, day, HasComp<CraftedPriceComponent>(crate));
        }
        catch (SqliteException ex)
        {
            Log.Error($"Could not record a cargo chute sale: {ex}");
            return Unavailable(chute, seller);
        }

        if (saleNumber is not { } number)
        {
            _popup.PopupEntity(Loc.GetString("trade-mall-sale-limit", ("limit", TradeMallQuotaStore.DailyLimit)), chute, seller);
            return false;
        }

        tradePayout = cash.Count;
        if (number > TradeMallQuotaStore.DailyLimit)
        {
            var divisor = number - TradeMallQuotaStore.DailyLimit + 1;
            tradePayout = (int)Math.Max(1L, cash.Count / divisor);
            _popup.PopupEntity(Loc.GetString("trade-mall-discounted-sale", ("amount", tradePayout.Value)), chute, seller);
        }

        return true;
    }

    private bool IsCargoChute(EntityUid uid) =>
        TryPrototype(uid, out var machine) &&
        _prototypes.EnumerateAllParents<EntityPrototype>(machine.ID).Any(parent => parent.id == BaseCargoChute);

    internal bool IsTradeCrate(string id) =>
        _prototypes.TryIndex<EntityPrototype>(id, out var product) && IsTradeCrate(product);

    private bool IsTradeCrate(EntityPrototype product) =>
        product.TryGetComponent<TagComponent>(out var tags, EntityManager.ComponentFactory) &&
        _tags.HasTag(tags, TradeCrate);

    private bool TryGetPlayer(EntityUid uid, out Guid player)
    {
        if (TryComp<ActorComponent>(uid, out var actor))
        {
            player = actor.PlayerSession.UserId.UserId;
            return true;
        }

        player = default;
        return false;
    }

    private bool Unavailable(EntityUid machine, EntityUid user)
    {
        _popup.PopupEntity(Loc.GetString("trade-mall-quota-unavailable"), machine, user);
        return false;
    }
}
