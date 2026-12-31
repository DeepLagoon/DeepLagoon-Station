using Content.Server._Crescent.Dispenser;
using Content.Server.Cargo.Components;
using Content.Server.Examine;
using Content.Server.Lathe;
using Content.Server.Lathe.Components;
using Content.Server.Power.Components;
using Content.Server.Preferences.Managers;
using Content.Server.Stack;
using Content.Server.VendingMachines;
using Content.Shared._Crescent.Dispenser;
using Content.Shared._Mono.Economy;
using Content.Shared._Mono.Economy.Components;
using Content.Shared.Interaction;
using Content.Shared.Lathe;
using Content.Shared.Research.Prototypes;
using Content.Shared.Stacks;
using Content.Shared.VendingMachines;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class TradeMallQuotaTests
{
    [Test]
    public async Task MachinesApplySeparateQuotasToThePlayerAndDiscountOnlyCraftedCrates()
    {
        const int dailyLimit = 250;

        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var player = await server.AddDummySession("trade_mall_player");
        var other = await server.AddDummySession("trade_mall_other_player");
        var preferences = server.ResolveDependency<IServerPreferencesManager>();
        await PoolManager.WaitUntil(server, () =>
            preferences.TryGetCachedPreferences(player.UserId, out _) &&
            preferences.TryGetCachedPreferences(other.UserId, out _));

        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            var buyer = e.SpawnEntity("MobHumanDummy", map.GridCoords);
            Assert.That(server.PlayerMan.SetAttachedEntity(player, buyer), Is.True);
            var otherBuyer = e.SpawnEntity("MobHumanDummy", map.GridCoords);
            Assert.That(server.PlayerMan.SetAttachedEntity(other, otherBuyer), Is.True);

            var stacks = e.System<StackSystem>();
            var containers = e.System<SharedContainerSystem>();
            var cash = e.System<SharedCreditReceiverSystem>();
            var vending = e.System<VendingMachineSystem>();
            var examine = e.System<ExamineSystem>();
            var loc = server.ResolveDependency<ILocalizationManager>();

            void CheckRemaining(EntityUid target, EntityUid user, int purchases, int sales)
            {
                var text = examine.GetExamineText(target, user).ToString();
                var expected = loc.GetString("trade-mall-examine-remaining",
                    ("purchases", purchases), ("sales", sales), ("limit", dailyLimit));
                Assert.That(text, Does.Contain(expected));
                Assert.That(text, Does.Contain(loc.GetString("trade-mall-examine-reset")));
                Assert.That(text, Does.Contain("00:00"));
                var hint = loc.GetString("trade-mall-examine-crafted-only");
                Assert.That(text.Contains(hint), Is.EqualTo(sales == 0));
            }

            int CountSpawned(string id)
            {
                var count = 0;
                var query = e.EntityQueryEnumerator<MetaDataComponent>();
                while (query.MoveNext(out var uid, out var metadata))
                {
                    if (metadata.EntityPrototype?.ID == id && !e.IsQueuedForDeletion(uid))
                        count++;
                }
                return count;
            }

            (EntityUid Machine, VendingMachineComponent Component, string Product) PrepareVendor(string id, string product)
            {
                var machine = e.SpawnEntity(id, map.GridCoords);
                var power = e.GetComponent<ApcPowerReceiverComponent>(machine);
                power.NeedsPower = false;
                power.Powered = true;
                var receiver = e.GetComponent<CreditReceiverComponent>(machine);
                var payment = stacks.Spawn(3000000, "Credit", map.GridCoords);
                Assert.That(containers.Insert(payment, receiver.CashSlot.ContainerSlot!), Is.True);
                return (machine, e.GetComponent<VendingMachineComponent>(machine), product);
            }

            var vendors = new[]
            {
                PrepareVendor("VendingMachineTraderTradeMall", "TradeGoodEquipment"),
                PrepareVendor("VendingMachineTraderBaikal", "TradeGoodScrap"),
                PrepareVendor("VendingMachineTraderDepot", "TradeGoodAmmo"),
                PrepareVendor("VendingMachineTraderDepotAlt", "TradeGoodSupplies"),
            };

            // A request that cannot eject must leave the full purchase quota available.
            var (vendor, vendorComponent, equipment) = vendors[0];
            CheckRemaining(vendor, buyer, dailyLimit, dailyLimit);
            var coffee = e.SpawnEntity("VendingMachineCoffee", map.GridCoords);
            Assert.That(examine.GetExamineText(coffee, buyer).ToString(), Does.Not.Contain("00:00"));
            Assert.That(examine.GetExamineText(vendor, coffee).ToString(), Does.Not.Contain("00:00"));
            var power = e.GetComponent<ApcPowerReceiverComponent>(vendor);
            power.NeedsPower = true;
            power.Powered = false;
            vending.AuthorizedVend(vendor, buyer, InventoryType.Regular, equipment, vendorComponent);
            Assert.That(vendorComponent.Ejecting, Is.False);
            power.NeedsPower = false;
            power.Powered = true;

            for (var i = 0; i < dailyLimit; i++)
            {
                var (machine, component, item) = vendors[i % vendors.Length];
                var before = CountSpawned(item);
                vending.AuthorizedVend(machine, buyer, InventoryType.Regular, item, component);
                Assert.That(component.Ejecting, Is.True);
                Assert.That(component.NextItemToEject, Is.Null);
                Assert.That(CountSpawned(item), Is.EqualTo(before + 1));
                if (i == 0)
                {
                    var balance = cash.GetCashBalance(machine);
                    vending.AuthorizedVend(machine, buyer, InventoryType.Regular, item, component);
                    Assert.That(cash.GetCashBalance(machine), Is.EqualTo(balance));
                    CheckRemaining(machine, buyer, dailyLimit - 1, dailyLimit);
                }
                vending.Update(component.EjectDelay + 0.1f);
                Assert.That(component.Ejecting, Is.False);
                Assert.That(CountSpawned(item), Is.EqualTo(before + 1));
            }

            // Changing body or switching vendors keeps the same account quota.
            var seller = e.SpawnEntity("MobHumanDummy", map.GridCoords);
            Assert.That(server.PlayerMan.SetAttachedEntity(player, seller), Is.True);
            foreach (var (machine, component, item) in vendors)
            {
                var beforeDenial = cash.GetCashBalance(machine);
                CheckRemaining(machine, seller, 0, dailyLimit);
                vending.AuthorizedVend(machine, seller, InventoryType.Regular, item, component);
                Assert.That(component.Ejecting, Is.False);
                Assert.That(cash.GetCashBalance(machine), Is.EqualTo(beforeDenial));
            }

            var (secondVendor, secondVendorComponent, scrap) = vendors[1];
            const string manifest = "PaperWrittenDispenserTradeMallRequesting";
            // Both the forced and the timed random ejection must ignore every trade crate.
            foreach (var (machine, component, item) in vendors)
            {
                var entry = component.Inventory[item];
                var paper = component.Inventory[manifest];
                component.Inventory.Clear();
                component.Inventory.Add(item, entry);
                var count = CountSpawned(item);
                var charges = component.EjectRandomCounter;
                Assert.That(charges, Is.Positive);
                vending.EjectRandom(machine, false, true, component);
                vending.EjectRandom(machine, false, false, component);
                Assert.That(component.Ejecting, Is.False);
                Assert.That(component.EjectRandomCounter, Is.EqualTo(charges));
                Assert.That(CountSpawned(item), Is.EqualTo(count));
                component.Inventory.Add(manifest, paper);
                var papers = CountSpawned(manifest);
                vending.EjectRandom(machine, false, true, component);
                Assert.That(CountSpawned(manifest), Is.EqualTo(papers + 1));
                Assert.That(CountSpawned(item), Is.EqualTo(count));
            }

            vending.AuthorizedVend(secondVendor, seller, InventoryType.Regular, manifest, secondVendorComponent);
            Assert.That(secondVendorComponent.NextItemToEject, Is.EqualTo(manifest));
            vending.Update(secondVendorComponent.EjectDelay + 0.1f);
            var beforeScrap = CountSpawned(scrap);
            vending.AuthorizedVend(secondVendor, otherBuyer, InventoryType.Regular, scrap, secondVendorComponent);
            Assert.That(CountSpawned(scrap), Is.EqualTo(beforeScrap + 1));
            vending.Update(secondVendorComponent.EjectDelay + 0.1f);

            const string chemicals = "TradeGoodChemicalSupplies";
            const string ammo = "TradeGoodAmmo";
            var dispenser = e.System<DispenserSystem>();
            var mall = e.SpawnEntity("CargoChuteTradeMall", map.GridCoords);
            var depot = e.SpawnEntity("CargoChuteDepot", map.GridCoords);
            var helios = e.SpawnEntity("CargoChuteHideout", map.GridCoords);
            var offers = new (EntityUid Chute, string Product, int Price)[]
            {
                (mall, chemicals, 5000),
                (depot, chemicals, 2000),
                (helios, chemicals, 6000),
                (e.SpawnEntity("CargoChuteZvezda", map.GridCoords), chemicals, 2000),
                (e.SpawnEntity("CargoChuteDepotAlt", map.GridCoords), ammo, 10000),
                (e.SpawnEntity("CargoChuteBaikal", map.GridCoords), ammo, 8000),
                (e.SpawnEntity("CargoChuteTSFMC", map.GridCoords), chemicals, 4500),
                (e.SpawnEntity("CargoChuteJupiter", map.GridCoords), chemicals, 11000),
                (e.SpawnEntity("CargoChuteMD", map.GridCoords), chemicals, 3000),
                (e.SpawnEntity("CargoChuteExped", map.GridCoords), ammo, 7000),
            };

            void Offer(EntityUid machine, EntityUid user, EntityUid crate)
            {
                e.EventBus.RaiseLocalEvent(machine, new InteractUsingEvent(user, crate, machine, map.GridCoords));
            }

            EntityUid FindOutput<T>(string id) where T : IComponent
            {
                EntityUid? found = null;
                var query = e.EntityQueryEnumerator<T, MetaDataComponent>();
                while (query.MoveNext(out var uid, out _, out var meta))
                {
                    if (meta.EntityPrototype?.ID != id || e.IsQueuedForDeletion(uid))
                        continue;

                    Assert.That(found, Is.Null, $"Expected a single {id}");
                    found = uid;
                }

                Assert.That(found, Is.Not.Null, $"Expected {id} to be dispensed");
                return found!.Value;
            }

            void CheckPayout(EntityUid chute, int price, int amount)
            {
                var component = e.GetComponent<DispenserComponent>(chute);
                Assert.That(component.Dispensing, Is.True);
                var payout = FindOutput<StackComponent>($"SpaceCash{price}");
                Assert.That(stacks.GetCount(payout), Is.EqualTo(amount));
                e.DeleteEntity(payout);
                dispenser.Update(component.DispenseTime + 0.1f);
                Assert.That(component.Dispensing, Is.False);
                Assert.That(CountSpawned($"SpaceCash{price}"), Is.Zero);
            }

            for (var i = 0; i < dailyLimit; i++)
            {
                var (chute, product, price) = offers[i % offers.Length];
                if (i < offers.Length)
                    CheckRemaining(chute, seller, 0, dailyLimit - i);
                var crate = e.SpawnEntity(product, map.GridCoords);
                Offer(chute, seller, crate);
                Assert.That(e.IsQueuedForDeletion(crate), Is.True);
                if (i == 0)
                {
                    var blocked = e.SpawnEntity(product, map.GridCoords);
                    Offer(chute, seller, blocked);
                    Assert.That(e.IsQueuedForDeletion(blocked), Is.False);
                    CheckRemaining(chute, seller, 0, dailyLimit - 1);
                }
                CheckPayout(chute, price, price);
            }

            foreach (var (chute, product, _) in offers)
            {
                CheckRemaining(chute, seller, 0, 0);
                var uncrafted = e.SpawnEntity(product, map.GridCoords);
                Offer(chute, seller, uncrafted);
                Assert.That(e.IsQueuedForDeletion(uncrafted), Is.False);
                Assert.That(e.GetComponent<DispenserComponent>(chute).Dispensing, Is.False);
            }

            var lathe = e.SpawnEntity("Autolathe", map.GridCoords);
            var latheComponent = e.GetComponent<LatheComponent>(lathe);
            var recipe = server.ResolveDependency<IPrototypeManager>().Index<LatheRecipePrototype>(chemicals);
            // The divisor follows the seller across chutes, but the base price follows the chute.
            foreach (var (chute, price, amount) in new[] { (helios, 6000, 3000), (mall, 5000, 1666), (depot, 2000, 500) })
            {
                latheComponent.CurrentRecipe = recipe;
                var producing = e.EnsureComponent<LatheProducingComponent>(lathe);
                producing.Actor = otherBuyer;
                e.System<LatheSystem>().FinishProducing(lathe, latheComponent, producing);
                var crafted = FindOutput<CraftedPriceComponent>(chemicals);
                Offer(chute, seller, crafted);
                Assert.That(e.IsQueuedForDeletion(crafted), Is.True);
                var otherChute = chute == mall ? depot : mall;
                Offer(otherChute, seller, crafted);
                Assert.That(e.GetComponent<DispenserComponent>(otherChute).Dispensing, Is.False);
                CheckPayout(chute, price, amount);
            }

            CheckRemaining(depot, seller, 0, 0);
            CheckRemaining(secondVendor, seller, 0, 0);
            CheckRemaining(depot, otherBuyer, dailyLimit - 1, dailyLimit);
            var otherCrate = e.SpawnEntity(chemicals, map.GridCoords);
            Offer(depot, otherBuyer, otherCrate);
            Assert.That(e.IsQueuedForDeletion(otherCrate), Is.True);
            CheckPayout(depot, 2000, 2000);
            CheckRemaining(secondVendor, otherBuyer, dailyLimit - 1, dailyLimit - 1);
            CheckRemaining(depot, otherBuyer, dailyLimit - 1, dailyLimit - 1);

            // Removing a machine during its cooldown cannot lose or duplicate either delivery.
            var (temporary, temporaryComponent, supplies) = PrepareVendor("VendingMachineTraderDepotAlt", "TradeGoodSupplies");
            var beforeSupplies = CountSpawned(supplies);
            vending.AuthorizedVend(temporary, otherBuyer, InventoryType.Regular, supplies, temporaryComponent);
            Assert.That(temporaryComponent.Ejecting, Is.True);
            e.DeleteEntity(temporary);
            vending.Update(temporaryComponent.EjectDelay + 0.1f);
            Assert.That(CountSpawned(supplies), Is.EqualTo(beforeSupplies + 1));

            var temporaryChute = e.SpawnEntity("CargoChuteTradeMall", map.GridCoords);
            var handedOver = e.SpawnEntity(chemicals, map.GridCoords);
            Offer(temporaryChute, seller, handedOver);
            Assert.That(e.IsQueuedForDeletion(handedOver), Is.False);
            Offer(temporaryChute, otherBuyer, handedOver);
            Assert.That(e.IsQueuedForDeletion(handedOver), Is.True);
            e.DeleteEntity(temporaryChute);
            dispenser.Update(1f);
            Assert.That(stacks.GetCount(FindOutput<StackComponent>("SpaceCash5000")), Is.EqualTo(5000));
            CheckRemaining(depot, otherBuyer, dailyLimit - 2, dailyLimit - 2);
            CheckRemaining(depot, seller, 0, 0);
        });
        await server.RemoveDummySession(player);
        await server.RemoveDummySession(other);
        await pair.CleanReturnAsync();
    }
}
