using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._NF.Bank;
using Content.Server._NF.SectorServices;
using Content.Server._NF.Shipyard.Components;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._NF.Station.Components;
using Content.Server.Power.Components;
using Content.Server.Station.Systems;
using Content.Server.StationRecords;
using Content.Server.Store.Systems;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Server._DeepLagoon.Shipyard;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Access;
using Robust.Shared.Prototypes;
using Content.Shared.Station.Components;
using Content.Shared.Store;
using Content.Shared.Store.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class UndergroundVoucherTests
{
    [Test]
    public async Task PhaethonPurchaseRetainsItsFactionAccess()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var world = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Enabled, false);
            var e = pair.Server.EntMan;
            e.EnsureComponent<VesselComponent>(world.Grid).VesselId = "Gungnir";
            var door = e.SpawnEntity("AirlockShuttleSyndicateRogueLocked", world.GridCoords);
            var buyer = e.SpawnEntity("MobHumanDummy", world.GridCoords);
            e.EventBus.RaiseEvent(EventSource.Local, new ShipyardShuttlePurchaseEvent(world.Grid, buyer, true));
            Assert.That(e.HasComponent<UndergroundVesselAccessComponent>(world.Grid), Is.False);
            var access = e.System<AccessReaderSystem>();
            Assert.That(access.GetMainAccessReader(door, out var reader), Is.True);
            Assert.That(access.AreAccessTagsAllowed(new[] { new ProtoId<AccessLevelPrototype>("Pirate") }, reader!.Value.Comp), Is.True);
            Assert.That(access.AreAccessTagsAllowed(new[] { new ProtoId<AccessLevelPrototype>("Underground") }, reader.Value.Comp), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AuthoredPostInitVendorOffersAndSellsOldAndNewVouchersAtExactPrices()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            e.System<SharedMapSystem>().CreateMap(out var map);
            Assert.That(e.System<MapLoaderSystem>().TryLoadGrid(map, new ResPath("/Maps/_Mono/POI/underground.yml"), out var loaded), Is.True);
            EntityUid vendor = default;
            var query = e.EntityQueryEnumerator<StoreComponent, TransformComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out _, out var transform, out var meta))
                if (transform.GridUid == loaded!.Value.Owner && meta.EntityPrototype?.ID == "VendingMachineUndergroundRequisitions") vendor = uid;
            Assert.That(vendor, Is.Not.EqualTo(default(EntityUid)));
            var store = e.GetComponent<StoreComponent>(vendor);
            var buyer = e.SpawnEntity("MobHumanDummy", e.GetComponent<TransformComponent>(vendor).Coordinates);
            var system = e.System<StoreSystem>();
            foreach (var (listing, product, cost) in new[]
            {
                ("UplinkUndergroundShipVoucher", "ShipVoucherUnderground", 100),
                ("UplinkUndergroundShipVoucherHydra", "ShipVoucherUndergroundHydra", 150),
                ("UplinkUndergroundShipVoucherInfiltrator", "ShipVoucherUndergroundInfiltrator", 200),
                ("UplinkUndergroundShipVoucherKleshorHunter", "ShipVoucherUndergroundKlesh", 50),
            })
            {
                Assert.That(system.GetAvailableListings(buyer, vendor, store).Any(l => l.ID == listing), Is.True, listing);
                store.Balance["Telecrystal"] = cost - 1;
                var before = store.BoughtEntities.Count;
                e.EventBus.RaiseLocalEvent(vendor, new StoreBuyListingMessage(listing) { Actor = buyer });
                Assert.That(store.BoughtEntities.Count, Is.EqualTo(before));
                store.Balance["Telecrystal"] = cost;
                e.EventBus.RaiseLocalEvent(vendor, new StoreBuyListingMessage(listing) { Actor = buyer });
                Assert.That(store.Balance["Telecrystal"].Int(), Is.Zero);
                Assert.That(store.BoughtEntities.Any(uid => e.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == product), Is.True);
            }
            var ordinary = e.SpawnEntity("VendingMachineSyndieContraband", e.GetComponent<TransformComponent>(vendor).Coordinates);
            Assert.That(system.GetAvailableListings(buyer, ordinary, e.GetComponent<StoreComponent>(ordinary))
                .Any(l => l.ID.StartsWith("UplinkUndergroundShipVoucher")), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NewVouchersDeliverEachPromisedVesselWithoutAnAdditionalBankCharge()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var server = pair.Server;
        var e = server.EntMan;
        var world = await pair.CreateTestMap();
        var user = pair.Player!;
        EntityUid console = default, buyer = default;
        long balance = 0;
        var shipyard = e.System<ShipyardSystem>();
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(RecoveryCVars.Enabled, false);
            var station = e.SpawnEntity("StandardFrontierOutpost", MapCoordinates.Nullspace);
            e.EnsureComponent<StationDataComponent>(station);
            e.EnsureComponent<StationRecordsComponent>(station);
            e.EnsureComponent<StationSectorServiceHostComponent>(station);
            e.System<StationSystem>().AddGridToStation(station, world.Grid);
            console = e.SpawnEntity("ComputerShipyardSyndicate", world.GridCoords);
            e.RemoveComponent<ApcPowerReceiverComponent>(console);
            buyer = e.SpawnEntity("MobHumanDummy", world.GridCoords);
            server.PlayerMan.SetAttachedEntity(user, buyer);
            Assert.That(e.System<BankSystem>().TryGetBalance(user, out balance), Is.True);
            e.System<BankSystem>().SetConfirmedBankBalance(buyer, balance);
            e.System<SharedUserInterfaceSystem>().OpenUi(console, ShipyardConsoleUiKey.Syndicate, buyer);
        });
        foreach (var (product, vessel) in new[]
        {
            ("ShipVoucherUndergroundHydra", "Hydra"),
            ("ShipVoucherUndergroundInfiltrator", "Infiltrator"),
            ("ShipVoucherUndergroundKlesh", "Klesh"),
            ("ShipVoucherUndergroundKlesh", "Hunter"),
            ("ShipVoucherUnderground", "UndergroundGungnir"),
        })
        {
            EntityUid voucher = default;
            await server.WaitAssertion(() =>
            {
                var slot = e.GetComponent<ShipyardConsoleComponent>(console).TargetIdSlot.ContainerSlot!;
                if (slot.ContainedEntity is { } old) e.System<SharedContainerSystem>().Remove(old, slot);
                voucher = e.SpawnEntity(product, world.GridCoords);
                Assert.That(e.System<SharedContainerSystem>().Insert(voucher, slot), Is.True);
                var available = shipyard.GetAvailableShuttles(console, ShipyardConsoleUiKey.Syndicate, targetId: voucher).available;
                Assert.That(available, Does.Contain(vessel));
                Assert.That(available, Does.Not.Contain("Wyvern_mini"));
                e.EventBus.RaiseLocalEvent(console, new ShipyardConsolePurchaseMessage(vessel, 0) { Actor = buyer, UiKey = ShipyardConsoleUiKey.Syndicate });
                e.EventBus.RaiseLocalEvent(console, new ShipyardConsolePurchaseMessage(vessel, 0) { Actor = buyer, UiKey = ShipyardConsoleUiKey.Syndicate });
                Assert.That(shipyard.PendingShuttlePreparations, Is.EqualTo(1), vessel);
            });
            var deadline = Stopwatch.StartNew();
            while (shipyard.PendingShuttlePreparations > 0 && deadline.Elapsed < TimeSpan.FromSeconds(120))
            { await pair.RunTicksSync(1); await Task.Delay(1); }
            await server.WaitAssertion(() =>
            {
                Assert.That(shipyard.PendingShuttlePreparations, Is.Zero, vessel);
                Assert.That(e.GetComponent<ShipyardVoucherComponent>(voucher).RedemptionsLeft, Is.Zero, vessel);
                var deed = e.GetComponent<ShuttleDeedComponent>(voucher);
                Assert.That(deed.ShuttleUid, Is.Not.Null, vessel);
                Assert.That(e.EntityExists(deed.ShuttleUid!.Value), Is.True);
                var readers = e.EntityQueryEnumerator<AccessReaderComponent, TransformComponent>();
                var undergroundLocks = 0;
                while (readers.MoveNext(out _, out var reader, out var transform))
                {
                    if (transform.GridUid != deed.ShuttleUid) continue;
                    Assert.That(reader.AccessLists.SelectMany(group => group).Any(tag =>
                        tag.Id is "Pirate" or "PDVCommand" or "GrandVizier" or "SyndicateAgent" or "NuclearOperative"), Is.False, vessel);
                    if (!reader.AccessLists.Any(group => group.Contains("Underground"))) continue;
                    undergroundLocks++;
                    Assert.That(e.System<AccessReaderSystem>().AreAccessTagsAllowed(new[] { new ProtoId<AccessLevelPrototype>("Underground") }, reader), Is.True, vessel);
                }
                if (vessel == "UndergroundGungnir") Assert.That(undergroundLocks, Is.GreaterThan(0));
                Assert.That(e.System<BankSystem>().TryGetBalance(user, out var after), Is.True);
                Assert.That(after, Is.EqualTo(balance), "The voucher already pays for the ship.");
                e.EventBus.RaiseLocalEvent(console, new ShipyardConsolePurchaseMessage(vessel, 0) { Actor = buyer, UiKey = ShipyardConsoleUiKey.Syndicate });
                Assert.That(shipyard.PendingShuttlePreparations, Is.Zero);
            });
        }
        await pair.CleanReturnAsync();
    }
}
