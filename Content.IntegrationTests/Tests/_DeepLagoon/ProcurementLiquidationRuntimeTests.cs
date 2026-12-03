using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Economy;
using Content.Server._DeepLagoon.Exchange;
using Content.Server._NF.Bank;
using Content.Server.Cargo.Components;
using Content.Server.Cargo.Systems;
using Content.Server.Database;
using Content.Server.Power.Components;
using Content.Server.Preferences.Managers;
using Content.Shared.Cargo.BUI;
using Content.Shared.Cargo;
using Content.Shared._DeepLagoon.Exchange;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ProcurementLiquidationRuntimeTests
{
    private static T Complete<T>(ITaskManager tasks, Task<T> task) { tasks.BlockWaitOnTask(task); return task.GetAwaiter().GetResult(); }
    private static T Field<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    [Test]
    public async Task PalletShowsTheDiscountBeforeConsumingGoodsAndPaysConfirmedCashOnlyOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server; var e = server.EntMan; var map = await pair.CreateTestMap();
        var player = await server.AddDummySession("liquidation_supplier");
        var prefs = server.ResolveDependency<IServerPreferencesManager>();
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(player.UserId, out _));
        var database = server.ResolveDependency<IServerDbManager>();
        var tasks = server.ResolveDependency<ITaskManager>();
        var cargo = e.System<CargoSystem>();
        var begin = typeof(CargoSystem).GetMethod("BeginEconomySale", BindingFlags.NonPublic | BindingFlags.Instance)!;
        EntityUid console = default, actor = default, goods = default;
        CargoPalletConsoleComponent component = null!;
        CryptoConverterComponent converter = null!;
        long bank = 0;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SectorEconomyCVars.Enabled, true);
            server.CfgMan.SetCVar(SectorEconomyCVars.HourlyPerPlayer, 500);
            var epoch = Guid.NewGuid(); var at = SectorEconomySystem.UtcNow - 3600000;
            for (var minute = 0; minute <= 60; minute++)
                Complete(tasks, database.SampleSectorEconomyAsync(epoch, at + minute * 60000L, 30, new(HourlyPerPlayer: 500), []));
            var slot = prefs.GetPreferences(player.UserId).SelectedCharacterIndex;
            bank = Complete(tasks, database.ReadEconomyAccountAsync(player.UserId.UserId, slot)).Bank;
            actor = e.SpawnEntity("MobHumanDummy", map.GridCoords);
            e.EnsureComponent<MobStateComponent>(actor);
            server.PlayerMan.SetAttachedEntity(player, actor);
            Assert.That(e.System<BankSystem>().TryGetCharacter(player, out _, out _, out _), Is.True);
            console = e.SpawnEntity("ComputerPalletConsoleNFNormalMarket", map.GridCoords);
            component = e.GetComponent<CargoPalletConsoleComponent>(console);
            var power = e.GetComponent<ApcPowerReceiverComponent>(console); power.NeedsPower = false; power.Powered = true;
            var pallet = e.SpawnEntity("CargoPalletSell", map.GridCoords);
            e.System<SharedTransformSystem>().AnchorEntity(console); e.System<SharedTransformSystem>().AnchorEntity(pallet);
            e.System<SharedUserInterfaceSystem>().OpenUi(console, CargoPalletConsoleUiKey.Sale, actor);
            var manipulator = e.SpawnEntity("ComputerContribTelecrystalConverter", map.GridCoords);
            e.System<SharedTransformSystem>().AnchorEntity(manipulator);
            var manipulatorPower = e.GetComponent<ApcPowerReceiverComponent>(manipulator);
            manipulatorPower.NeedsPower = false; manipulatorPower.Powered = true;
            converter = e.GetComponent<CryptoConverterComponent>(manipulator);
            e.System<SharedUserInterfaceSystem>().OpenUi(manipulator, CryptoConverterUiKey.Key, actor);
            typeof(CryptoConverterSystem).GetMethod("OnAction", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(e.System<CryptoConverterSystem>(), [manipulator, converter, new CryptoConverterAction("refresh") { Actor = actor }]);
            goods = e.SpawnEntity("SheetPlastitanium1", map.GridCoords);
            e.System<SharedStackSystem>().SetCount(goods, 50);
        });
        await PoolManager.WaitUntil(server, () => e.System<SectorEconomySystem>().Ready);
        await PoolManager.WaitUntil(server, () => converter.Spot > 0);
        await server.WaitAssertion(() =>
        {
            Assert.That(converter.Spot, Is.EqualTo(100));
            Assert.That(converter.Address, Is.Empty);
            Assert.That(converter.Balance, Is.Zero, "Viewing the public course must not expose a wallet balance.");
        });
        await server.WaitAssertion(() => begin.Invoke(cargo, [console, component, actor, Guid.Empty]));
        await PoolManager.WaitUntil(server, () => !Field<System.Collections.Generic.HashSet<EntityUid>>(cargo, "_economyConsoles").Contains(console));
        Guid quote = default; long payment = 0;
        await server.WaitAssertion(() =>
        {
            var prepared = Field<IDictionary>(cargo, "_saleQuotes").Values.Cast<object>().Single();
            quote = (Guid)prepared.GetType().GetProperty("Id")!.GetValue(prepared)!;
            payment = (long)prepared.GetType().GetProperty("Payment")!.GetValue(prepared)!;
            Assert.That((long)prepared.GetType().GetProperty("DiscountedPayment")!.GetValue(prepared)!, Is.GreaterThan(0));
            Assert.That(e.EntityExists(goods), Is.True, "A quote must not consume the goods.");
            Assert.That(e.EntityQuery<StackComponent>().Where(s => s.StackTypeId == "Credit").Sum(s => s.Count), Is.Zero);
            begin.Invoke(cargo, [console, component, actor, quote]);
        });
        await PoolManager.WaitUntil(server, () => !Field<System.Collections.Generic.HashSet<EntityUid>>(cargo, "_economyConsoles").Contains(console));
        await server.WaitAssertion(() =>
        {
            Assert.That(e.EntityExists(goods) && !e.IsQueuedForDeletion(goods), Is.False);
            Assert.That(e.EntityQuery<StackComponent>().Where(s => s.StackTypeId == "Credit").Sum(s => (long)s.Count), Is.EqualTo(payment));
            var slot = prefs.GetPreferences(player.UserId).SelectedCharacterIndex;
            Assert.That(Complete(tasks, database.ReadEconomyAccountAsync(player.UserId.UserId, slot)).Bank, Is.EqualTo(bank));
            begin.Invoke(cargo, [console, component, actor, quote]);
        });
        await PoolManager.WaitUntil(server, () => !Field<System.Collections.Generic.HashSet<EntityUid>>(cargo, "_economyConsoles").Contains(console));
        await server.WaitAssertion(() => Assert.That(e.EntityQuery<StackComponent>()
            .Where(s => s.StackTypeId == "Credit").Sum(s => (long)s.Count), Is.EqualTo(payment)));
        await pair.CleanReturnAsync();
    }
}
