using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.PersonalStorage;
using Content.Server.Database;
using Content.Server.Preferences.Managers;
using Content.Server.Storage.Components;
using Content.Shared.Interaction;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PersonalStorageVoucherRuntimeTests
{
    private static T Complete<T>(ITaskManager tasks, Task<T> task) { tasks.BlockWaitOnTask(task); return task.GetAwaiter().GetResult(); }

    [Test]
    public async Task OnlyActualKitBuyerGetsOneReplacementAndRedemptionDoesNotChargeAgain()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var server = pair.Server; var e = server.EntMan; var world = await pair.CreateTestMap();
        var buyer = await server.AddDummySession("storage_kit_buyer"); var guest = await server.AddDummySession("storage_kit_guest");
        var prefs = server.ResolveDependency<IServerPreferencesManager>(); var db = server.ResolveDependency<IServerDbManager>();
        var tasks = server.ResolveDependency<ITaskManager>(); var scope = "boxtest" + Guid.NewGuid().ToString("N");
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(buyer.UserId, out _) && prefs.TryGetCachedPreferences(guest.UserId, out _));
        var previousRun = Guid.NewGuid(); EconomyAccount paidAccount = default!, guestAccount = default!;
        var system = e.System<PersonalStorageSystem>(); var recovery = e.System<CrashRecoverySystem>();
        EntityUid buyerBody = default, guestBody = default, console = default; long afterPurchase = 0;
        await server.WaitAssertion(() =>
        {
            paidAccount = Complete(tasks, db.ReadEconomyAccountAsync(buyer.UserId.UserId, prefs.GetPreferences(buyer.UserId).SelectedCharacterIndex));
            guestAccount = Complete(tasks, db.ReadEconomyAccountAsync(guest.UserId.UserId, prefs.GetPreferences(guest.UserId).SelectedCharacterIndex));
            var backend = typeof(ServerDbManager).GetField("_db", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(db)!;
            var options = (Func<DbContextOptions<SqliteServerDbContext>>)typeof(ServerDbSqlite).GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(backend)!;
            using (var context = new SqliteServerDbContext(options()))
                Complete(tasks, CrashRecoveryOperations.Boot(context, scope, previousRun, DateTime.UtcNow.AddHours(-1)));
            var funded = Complete(tasks, db.DepositBankAsync(buyer.UserId, paidAccount.Slot, paidAccount.Bank, 100000, expectedProfile: paidAccount.Profile));
            var product = Guid.NewGuid(); var invoice = new RecoveryPayment(scope, previousRun, [product], 100000, buyer.UserId.UserId, paidAccount.Profile);
            afterPurchase = Complete(tasks, db.WithdrawBankAsync(buyer.UserId, paidAccount.Slot, funded, 100000, recovery: invoice, expectedProfile: paidAccount.Profile));
            Complete(tasks, db.RecordPaidPersonalStorageBoxAsync(scope, previousRun, buyer.UserId.UserId, product));
            server.CfgMan.SetCVar(RecoveryCVars.Scope, scope); server.CfgMan.SetCVar(RecoveryCVars.Enabled, true);
            buyerBody = e.SpawnEntity("MobHumanDummy", world.GridCoords); guestBody = e.SpawnEntity("MobHumanDummy", world.GridCoords);
            server.PlayerMan.SetAttachedEntity(buyer, buyerBody); server.PlayerMan.SetAttachedEntity(guest, guestBody);
            recovery.RegisterBody(buyerBody, buyer.UserId.UserId, paidAccount.Profile, paidAccount.Slot);
            recovery.RegisterBody(guestBody, guest.UserId.UserId, guestAccount.Profile, guestAccount.Slot);
            console = e.SpawnEntity("ComputerMarketConsoleNFNormal", world.GridCoords);
            e.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>().SetCanCollide(console, false);
        });
        await PoolManager.WaitUntil(server, () => recovery.Ready, 3600);
        await server.WaitAssertion(() =>
        {
            var candidates = (Dictionary<Guid, EntityUid>)typeof(PersonalStorageSystem).GetField("_spawnCandidates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(system)!;
            candidates[buyer.UserId.UserId] = buyerBody; candidates[guest.UserId.UserId] = guestBody;
        });
        await PoolManager.WaitUntil(server, () => e.EntityQuery<PersonalStorageVoucherComponent>(true).Count() == 1, 1800);
        EntityUid voucher = default; Guid claim = default;
        await server.WaitAssertion(() =>
        {
            var token = e.EntityQuery<PersonalStorageVoucherComponent>(true).Single(); voucher = token.Owner; claim = token.Claim;
            Assert.That(token.User, Is.EqualTo(buyer.UserId.UserId));
            var use = new AfterInteractEvent(buyerBody, voucher, console, world.GridCoords, true);
            e.EventBus.RaiseLocalEvent(voucher, use); Assert.That(use.Handled, Is.True);
            e.EventBus.RaiseLocalEvent(voucher, new AfterInteractEvent(buyerBody, voucher, console, world.GridCoords, true));
        });
        IDictionary Work() => (IDictionary)typeof(PersonalStorageSystem).GetField("_work", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(system)!;
        await PoolManager.WaitUntil(server, () => Work().Count == 0, 1800);
        await server.WaitAssertion(() =>
        {
            Assert.That(e.EntityExists(voucher), Is.False);
            var bundle = e.EntityQuery<PersonalStoragePurchaseBundleComponent>(true).Single().Owner;
            Assert.That(e.GetComponent<EntityStorageComponent>(bundle).Contents.ContainedEntities.Select(uid => e.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID),
                Is.EquivalentTo(new[] { "DLPersonalStorageBox", "DLPersonalStorageTransporter" }));
            // A copied physical paper with the old durable token cannot create a second kit.
            var duplicate = e.SpawnEntity("DLPersonalStorageCrashVoucher", world.GridCoords);
            var copied = e.GetComponent<PersonalStorageVoucherComponent>(duplicate);
            copied.User = buyer.UserId.UserId; copied.Run = recovery.RunIdentity; copied.Claim = claim;
            e.EventBus.RaiseLocalEvent(duplicate, new AfterInteractEvent(buyerBody, duplicate, console, world.GridCoords, true));
        });
        await PoolManager.WaitUntil(server, () => Work().Count == 0, 1800);
        await server.WaitAssertion(() => Assert.That(e.EntityQuery<PersonalStoragePurchaseBundleComponent>(true).Count(), Is.EqualTo(1)));
        Assert.That((await db.ReadEconomyAccountAsync(buyer.UserId.UserId, paidAccount.Slot)).Bank, Is.EqualTo(afterPurchase));
        Assert.That((await db.GetPersonalStorageAsync(scope, recovery.RunIdentity, guest.UserId.UserId)).CrashVoucher, Is.False);
        await recovery.CloseNormally(); await recovery.StopWorker(); await pair.CleanReturnAsync();
    }
}
