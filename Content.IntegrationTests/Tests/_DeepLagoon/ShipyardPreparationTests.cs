#nullable enable
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._NF.Shipyard.Components;
using Content.Server._NF.Bank;
using Content.Server._NF.SectorServices;
using Content.Server._NF.ShuttleRecords;
using Content.Server.StationRecords;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.Station.Systems;
using Content.Server.Power.Components;
using Content.Server._Mono.ShipRepair;
using Content.Server._DeepLagoon.Performance;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Bank.Components;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.Economy;
using Content.Shared._Mono.CCVar;
using Content.Shared.Access.Components;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Station.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ShipyardPreparationTests
{
    [TestCase("success", true)]
    [TestCase("close", true)]
    [TestCase("card", true)]
    [TestCase("body", true)]
    [TestCase("success", false)]
    [TestCase("funds", false)]
    [TestCase("price", false)]
    [TestCase("price-funds", false)]
    [TestCase("refresh-price", false)]
    public async Task ConsolePreparationRevalidatesAndPaysExactlyOnce(string action, bool useVoucher)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var world = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var session = server.PlayerMan.Sessions.Single();
        EntityUid console = default, buyer = default, card = default;
        long balance = 0;
        var purchasePrice = 535787;
        var refreshPrice = action == "refresh-price";
        var priceChanges = action is "price" or "price-funds" || refreshPrice;
        var repriced = !refreshPrice;
        var system = entities.System<ShipyardSystem>();
        void Purchase() => entities.EventBus.RaiseLocalEvent(console,
            new ShipyardConsolePurchaseMessage("Wyvern_mini", refreshPrice ? -1 : 535787) { Actor = buyer, UiKey = ShipyardConsoleUiKey.Expedition });
        void ChangePrice()
        {
            var economy = entities.System<SectorEconomySystem>();
            economy.Purchased("ship:Wyvern_mini", 5);
            purchasePrice = (int)economy.Quote("ship:Wyvern_mini", 535787);
            Assert.That(purchasePrice, Is.GreaterThan(535787));
            repriced = true;
        }
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(RecoveryCVars.Enabled, false);
            server.CfgMan.SetCVar(MonoCVars.DepositEnabled, true);
            server.CfgMan.SetCVar(SectorEconomyCVars.Enabled, priceChanges);
            if (priceChanges)
            {
                // Keep periodic database sampling out of the deliberately controlled price change.
                var economy = entities.System<SectorEconomySystem>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(SectorEconomySystem).GetField("_nextSample", flags)!.SetValue(economy, TimeSpan.MaxValue);
                typeof(SectorEconomySystem).GetField("_nextMaterials", flags)!.SetValue(economy, TimeSpan.MaxValue);
            }
            var station = entities.SpawnEntity("StandardFrontierOutpost", MapCoordinates.Nullspace);
            entities.EnsureComponent<StationDataComponent>(station);
            entities.EnsureComponent<StationRecordsComponent>(station);
            entities.EnsureComponent<StationSectorServiceHostComponent>(station);
            entities.System<StationSystem>().AddGridToStation(station, world.Grid);
            console = entities.SpawnEntity("ComputerShipyardExpedition", world.GridCoords);
            entities.RemoveComponent<AccessReaderComponent>(console);
            entities.RemoveComponent<ApcPowerReceiverComponent>(console);
            buyer = entities.SpawnEntity("MobHumanDummy", world.GridCoords);
            entities.EnsureComponent<BankAccountComponent>(buyer);
            server.PlayerMan.SetAttachedEntity(session, buyer);
            Assert.That(entities.System<BankSystem>().TryBankDeposit(buyer, 2000000), Is.True);
            balance = entities.GetComponent<BankAccountComponent>(buyer).Balance;
            card = entities.SpawnEntity("CaptainIDCard", world.GridCoords);
            if (useVoucher)
            {
                var voucher = entities.EnsureComponent<ShipyardVoucherComponent>(card);
                voucher.ConsoleType = ShipyardConsoleUiKey.Expedition;
                voucher.RedemptionsLeft = 2;
                voucher.Vessels.Add("Wyvern_mini");
                voucher.Cooldown = TimeSpan.Zero;
            }
            var slot = entities.GetComponent<ShipyardConsoleComponent>(console).TargetIdSlot.ContainerSlot!;
            Assert.That(entities.System<SharedContainerSystem>().Insert(card, slot), Is.True);
            entities.System<SharedUserInterfaceSystem>().OpenUi(console, ShipyardConsoleUiKey.Expedition, buyer);
            Assert.That(system.GetAvailableShuttles(console, targetId: card).available, Does.Contain("Wyvern_mini"));
            Purchase(); Purchase();
            Assert.That(system.PendingShuttlePreparations, Is.EqualTo(refreshPrice ? 0 : 1), "A repeated click must not queue another ship.");
            if (refreshPrice)
                Assert.That(entities.System<DeferredPurchaseSystem>().IsPending(console, buyer, "ship:Wyvern_mini"), Is.True);
            Assert.That(entities.HasComponent<ShuttleDeedComponent>(card), Is.False);
            Assert.That(entities.GetComponent<BankAccountComponent>(buyer).Balance, Is.EqualTo(balance));
            if (useVoucher) Assert.That(entities.GetComponent<ShipyardVoucherComponent>(card).RedemptionsLeft, Is.EqualTo(2));
            switch (action)
            {
                case "close": entities.System<SharedUserInterfaceSystem>().CloseUi(console, ShipyardConsoleUiKey.Expedition, buyer); break;
                case "card": entities.System<SharedContainerSystem>().Remove(card, slot); break;
                case "body": server.PlayerMan.SetAttachedEntity(session, null); break;
                case "funds":
                    Assert.That(entities.System<BankSystem>().TryBankWithdraw(buyer, balance - 1), Is.True);
                    balance = 1;
                    break;
                case "price": ChangePrice(); break;
                case "price-funds":
                    ChangePrice();
                    Assert.That(entities.System<BankSystem>().TryBankWithdraw(buyer, balance - 535787), Is.True);
                    balance = 535787;
                    break;
            }
        });
        var deadline = Stopwatch.StartNew();
        var pending = true;
        while (pending && deadline.Elapsed < TimeSpan.FromSeconds(90))
        {
            await pair.RunTicksSync(1);
            await server.WaitAssertion(() =>
            {
                if (refreshPrice && !repriced && system.PendingShuttlePreparations != 0)
                    ChangePrice();
                pending = system.PendingShuttlePreparations != 0 ||
                    entities.System<DeferredPurchaseSystem>().IsPending(console, buyer, "ship:Wyvern_mini");
            });
            await Task.Delay(1);
        }
        await server.WaitAssertion(() =>
        {
            Assert.That(pending, Is.False);
            Assert.That(repriced, Is.True);
            var purchased = action is "success" or "price" or "refresh-price";
            Assert.That(entities.HasComponent<ShuttleDeedComponent>(card), Is.EqualTo(purchased));
            Assert.That(entities.System<BankSystem>().TryGetBalance(session, out var accountBalance), Is.True);
            Assert.That(accountBalance, Is.EqualTo(balance - (purchased && !useVoucher ? purchasePrice : 0)),
                "Detaching clears the body's display component, but must not change the character's account.");
            if (useVoucher)
                Assert.That(entities.GetComponent<ShipyardVoucherComponent>(card).RedemptionsLeft, Is.EqualTo(purchased ? 1 : 2));
            if (purchased)
            {
                var deed = entities.GetComponent<ShuttleDeedComponent>(card);
                Assert.That(deed.ShuttleUid, Is.Not.Null);
                Assert.That(entities.GetComponent<ShipRepairDataComponent>(deed.ShuttleUid!.Value).Chunks, Is.Not.Empty);
                Assert.That(entities.GetComponent<ParkingShuttleComponent>(deed.ShuttleUid.Value).OwnerAccount, Is.EqualTo(session.UserId.UserId),
                    "The final purchase event, after payment and deed creation, must complete.");
                Assert.That(entities.System<ShuttleRecordsSystem>().TryGetRecord(entities.GetNetEntity(deed.ShuttleUid.Value), out _), Is.True);
                Assert.That(entities.System<SharedUserInterfaceSystem>().TryGetUiState<ShipyardConsoleInterfaceState>(console,
                    ShipyardConsoleUiKey.Expedition, out var state), Is.True);
                Assert.That(state!.ShipDeedTitle, Is.Not.Null);
                Purchase();
                Assert.That(system.PendingShuttlePreparations, Is.Zero, "The deed prevents a second purchase.");
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task InterruptedBlueprintDoesNotReplaceThePublishedSnapshot()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.SpawnEntity("WallSolid", world.GridCoords);
            var repair = entities.System<ShipRepairSystem>();
            repair.GenerateRepairData(world.Grid);
            var original = entities.GetComponent<ShipRepairDataComponent>(world.Grid);
            var chunks = original.Chunks;
            var palette = original.EntityPalette;
            var version = original.SnapshotVersion;
            using (var steps = repair.GenerateRepairDataSteps(world.Grid).GetEnumerator())
                Assert.That(steps.MoveNext(), Is.True);
            Assert.That(original.Chunks, Is.SameAs(chunks));
            Assert.That(original.EntityPalette, Is.SameAs(palette));
            Assert.That(original.SnapshotVersion, Is.EqualTo(version));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancelledPreparationRemovesPrivateMapAndPartialAllocations(bool afterAllocation)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        var valid = true;
        var completed = 0;
        var released = 0;
        EntityUid station = default;
        EntityUid[] allocations = [];
        EntityUid? privateMap = null;
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            station = entities.SpawnEntity(null, MapCoordinates.Nullspace);
#pragma warning disable RA0002
            entities.EnsureComponent<StationDataComponent>(station).Grids.Add(world.Grid);
#pragma warning restore RA0002
            Assert.That(entities.System<ShipyardSystem>().TryQueuePurchaseShuttle(station,
                new ResPath("/SharedMaps/_Mono/Shuttles/Imported/Expedition/Wyvern_mini.yml"), () => valid,
                _ => completed++, () => released++), Is.True);
        });
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(60) && privateMap == null)
        {
            await pair.RunTicksSync(1);
            await pair.Server.WaitAssertion(() =>
            {
                var system = pair.Server.EntMan.System<ShipyardSystem>();
                var active = typeof(ShipyardSystem).GetField("_activePreparation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(system);
                if (active == null) return;
                var type = active.GetType();
                var load = (MapLoaderSystem.IncrementalGridLoad?)type.GetField("Load")!.GetValue(active);
                if (load == null || afterAllocation && load.Entities.Count == 0) return;
                allocations = load.Entities.ToArray();
                privateMap = (EntityUid?)type.GetField("Map")!.GetValue(active);
                valid = false;
            });
            await Task.Delay(1);
        }
        Assert.That(privateMap, Is.Not.Null);
        for (var tick = 0; tick < 500; tick++)
        {
            await pair.RunTicksSync(1);
            var gone = false;
            await pair.Server.WaitAssertion(() => gone = !pair.Server.EntMan.EntityExists(privateMap)
                && allocations.All(uid => !pair.Server.EntMan.EntityExists(uid)));
            if (gone) break;
        }
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(completed, Is.Zero);
            Assert.That(released, Is.EqualTo(1));
            Assert.That(pair.Server.EntMan.System<ShipyardSystem>().PendingShuttlePreparations, Is.Zero);
            Assert.That(pair.Server.EntMan.EntityExists(privateMap), Is.False);
            Assert.That(allocations.All(uid => !pair.Server.EntMan.EntityExists(uid)), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PreparedShuttlePublishesACompleteBlueprintAndCanBeRetained()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        EntityUid? result = null;
        var completed = 0;
        var released = 0;
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var station = entities.SpawnEntity(null, MapCoordinates.Nullspace);
#pragma warning disable RA0002
            entities.EnsureComponent<StationDataComponent>(station).Grids.Add(world.Grid);
#pragma warning restore RA0002
            Assert.That(entities.System<ShipyardSystem>().TryQueuePurchaseShuttle(station,
                new ResPath("/SharedMaps/_Mono/Shuttles/Imported/Expedition/Wyvern_mini.yml"), () => true,
                ready => { result = ready.Grid; ready.RetainGrid = true; completed++; }, () => released++), Is.True);
            Assert.That(result, Is.Null, "The request must not synchronously load a grid.");
        });
        var deadline = Stopwatch.StartNew();
        while (result == null && deadline.Elapsed < TimeSpan.FromSeconds(90))
        {
            await pair.RunTicksSync(1);
            await Task.Delay(1);
        }
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(released, Is.EqualTo(1));
            var blueprint = pair.Server.EntMan.GetComponent<ShipRepairDataComponent>(result!.Value);
            Assert.That(blueprint.Chunks, Is.Not.Empty);
            Assert.That(blueprint.SnapshotVersion, Is.Not.EqualTo(Guid.Empty));
            Assert.That(pair.Server.EntMan.GetComponent<MetaDataComponent>(result.Value).EntityPaused, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
