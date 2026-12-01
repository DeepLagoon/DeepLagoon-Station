#nullable enable
using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.PersonalStorage;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Database;
using Content.Server.Preferences.Managers;
using Content.Server.Station.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Interaction;
using Content.Shared.Station.Components;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Log;
using Robust.Shared.Containers;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CrashShipVoucherRuntimeTests
{
    private static T Complete<T>(ITaskManager tasks, Task<T> task) { tasks.BlockWaitOnTask(task); return task.GetAwaiter().GetResult(); }

    [Test]
    public async Task CrashedModelsAreRedeemedOnDemandOnceAndBypassTheModelLimit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var server = pair.Server; var e = server.EntMan; var world = await pair.CreateTestMap();
        var session = await server.AddDummySession("ship_crash_owner");
        var prefs = server.ResolveDependency<IServerPreferencesManager>();
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(session.UserId, out _));
        var db = server.ResolveDependency<IServerDbManager>(); var tasks = server.ResolveDependency<ITaskManager>();
        var scope = "shiptest" + Guid.NewGuid().ToString("N"); var previousRun = Guid.NewGuid();
        var ships = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var recovery = e.System<CrashRecoverySystem>(); var compensation = e.System<CrashShipRecoverySystem>();
        EntityUid actor = default, console = default; EconomyAccount account = default!;
        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<ILogManager>().GetSawmill("system.crash_ship_recovery").Level = LogLevel.Debug;
            account = Complete(tasks, db.ReadEconomyAccountAsync(session.UserId.UserId, prefs.GetPreferences(session.UserId).SelectedCharacterIndex));
            var backend = typeof(ServerDbManager).GetField("_db", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(db)!;
            var options = (Func<DbContextOptions<SqliteServerDbContext>>)typeof(ServerDbSqlite).GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(backend)!;
            // Only fixture setup uses a historical writer clock; the gameplay path boots the real run.
            using (var context = new SqliteServerDbContext(options()))
            {
                Complete(tasks, CrashRecoveryOperations.Boot(context, scope, previousRun, DateTime.UtcNow.AddHours(-1)));
                foreach (var id in ships)
                    Complete(tasks, PersonalStorageOperations.RegisterShip(context, scope, previousRun,
                        new(id, session.UserId.UserId, account.Profile, "Wyvern_mini", "Original model", "Syndicate", true,
                            Guid.NewGuid(), previousRun, Revision: 1, OriginalPrice: 535787)));
            }
            server.CfgMan.SetCVar(RecoveryCVars.Scope, scope); server.CfgMan.SetCVar(RecoveryCVars.Enabled, true);
            var station = e.SpawnEntity("StandardFrontierOutpost", MapCoordinates.Nullspace);
            e.EnsureComponent<StationDataComponent>(station);
            e.System<StationSystem>().AddGridToStation(station, world.Grid);
            console = e.SpawnEntity("ComputerShipyardExpedition", world.GridCoords);
            e.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>().SetCanCollide(console, false);
            actor = e.SpawnEntity("MobHumanDummy", world.GridCoords);
            server.PlayerMan.SetAttachedEntity(session, actor);
            recovery.RegisterBody(actor, session.UserId.UserId, account.Profile, account.Slot);
            // The original purchase limit is intentionally saturated after the first redemption.
            server.ResolveDependency<IPrototypeManager>().Index<VesselPrototype>("Wyvern_mini").LimitActive = 1;
        });
        await PoolManager.WaitUntil(server, () => recovery.Ready, 3600);
        await server.WaitAssertion(() =>
        {
            var candidates = (Dictionary<Guid, EntityUid>)typeof(CrashShipRecoverySystem).GetField("_candidates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(compensation)!;
            candidates[session.UserId.UserId] = actor;
        });
        await PoolManager.WaitUntil(server, () => e.EntityQuery<RecoveryShipVoucherComponent>(true).Count() == 2, 1800);
        await server.WaitAssertion(() => Assert.That(e.EntityQuery<RecoveryShipIdentityComponent>(true), Is.Empty,
            "A crash issues tokens, not every ship automatically at round start."));
        foreach (var id in ships)
        {
            EntityUid voucherUid = default;
            if (id == ships[0])
            {
                await server.WaitAssertion(() =>
                {
                    voucherUid = e.EntityQuery<RecoveryShipVoucherComponent>(true).Single(c => c.Ship == id).Owner;
                    e.EventBus.RaiseLocalEvent(voucherUid, new AfterInteractEvent(actor, voucherUid, console, world.GridCoords, true));
                });
                var authorizationDeadline = Stopwatch.StartNew(); var authorized = false;
                while (!authorized && authorizationDeadline.Elapsed < TimeSpan.FromSeconds(120))
                {
                    await pair.RunTicksSync(1);
                    await server.WaitAssertion(() =>
                    {
                        var yard = e.System<ShipyardSystem>();
                        var active = typeof(ShipyardSystem).GetField("_activePreparation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(yard);
                        var result = (ShipyardSystem.PreparedShuttle?)active?.GetType().GetField("Result")!.GetValue(active);
                        if (result is not { AuthorizationAccepted: true, Published: false }) return;
                        authorized = true;
                        server.PlayerMan.SetAttachedEntity(session, null);
                    });
                    await Task.Delay(1);
                }
                Assert.That(authorized, Is.True, "Exercise cancellation after the durable claim, before publication.");
                await PoolManager.WaitUntil(server, () => e.System<ShipyardSystem>().PendingShuttlePreparations == 0 &&
                    !((HashSet<Guid>)typeof(CrashShipRecoverySystem).GetField("_redeeming", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(compensation)!).Contains(id), 1800);
                Assert.That((await db.GetCrashShipsAsync(scope, recovery.RunIdentity, session.UserId.UserId, [])).Single(m => m.Identity == id).State, Is.EqualTo("voucher"));
                await server.WaitAssertion(() =>
                {
                    Assert.That(e.EntityExists(voucherUid), Is.True, "The original paper remains retryable after an unpublished claim.");
                    server.PlayerMan.SetAttachedEntity(session, actor);
                });
            }
            await server.WaitAssertion(() =>
            {
                voucherUid = e.EntityQuery<RecoveryShipVoucherComponent>(true).Single(c => c.Ship == id).Owner;
                var ev = new AfterInteractEvent(actor, voucherUid, console, world.GridCoords, true);
                e.EventBus.RaiseLocalEvent(voucherUid, ev);
                Assert.That(ev.Handled, Is.True, "The valid ship voucher must enter its authenticated gameplay handler.");
                e.EventBus.RaiseLocalEvent(voucherUid, new AfterInteractEvent(actor, voucherUid, console, world.GridCoords, true));
            });
            var deadline = Stopwatch.StartNew(); var done = false; var nextDiagnostic = TimeSpan.Zero;
            while (!done && deadline.Elapsed < TimeSpan.FromSeconds(120))
            {
                await pair.RunTicksSync(1);
                await server.WaitAssertion(() => done = !e.EntityExists(voucherUid));
                if (deadline.Elapsed >= nextDiagnostic)
                {
                    nextDiagnostic = deadline.Elapsed + TimeSpan.FromSeconds(10);
                    await server.WaitAssertion(() =>
                    {
                        var yard = e.System<ShipyardSystem>();
                        var active = typeof(ShipyardSystem).GetField("_activePreparation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(yard);
                        var load = active?.GetType().GetField("Load")!.GetValue(active);
                        TestContext.Progress.WriteLine($"Ship claim: pending={yard.PendingShuttlePreparations} phase={load?.GetType().GetProperty("Phase")?.GetValue(load)} prepared={active?.GetType().GetField("Prepared")?.GetValue(active)} setups={typeof(CrashShipRecoverySystem).GetField("_setups", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(compensation)?.GetType().GetProperty("Count")?.GetValue(typeof(CrashShipRecoverySystem).GetField("_setups", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(compensation))}");
                    });
                }
                await Task.Delay(1);
            }
            Assert.That(done, Is.True, "The only voucher must be consumed only after durable publication.");
            await server.WaitAssertion(() =>
            {
                var identity = e.EntityQuery<RecoveryShipIdentityComponent>(true).Single(c => c.Identity == id);
                Assert.That(identity.Account, Is.EqualTo(session.UserId.UserId));
                Assert.That(identity.InFlight, Is.False);
                Assert.That(e.GetComponent<VesselComponent>(identity.Owner).VesselId.Id, Is.EqualTo("Wyvern_mini"));
                Assert.That(e.GetComponent<TransformComponent>(identity.Owner).MapUid, Is.EqualTo(e.GetComponent<TransformComponent>(world.Grid).MapUid));
                Assert.That(identity.DeedCard, Is.Not.Null);
                Assert.That(e.GetComponent<ShuttleDeedComponent>(identity.DeedCard!.Value).ShuttleUid, Is.EqualTo(identity.Owner));
                var parking = e.GetComponent<ParkingShuttleComponent>(identity.Owner);
                Assert.That(parking.OriginFaction, Is.EqualTo("Syndicate"));
                Assert.That(parking.OriginalPrice, Is.EqualTo(535787));
            });
        }
        var models = await db.GetCrashShipsAsync(scope, recovery.RunIdentity, session.UserId.UserId, []);
        Assert.That(models.Select(m => m.State), Is.All.EqualTo("active"));
        Assert.That(models.Select(m => m.PurchasedWithVoucher), Is.All.True);
        Assert.That(models.Select(m => m.Faction), Is.All.EqualTo("Syndicate"));
        Assert.That((await db.ReadEconomyAccountAsync(session.UserId.UserId, account.Slot)).Bank, Is.EqualTo(account.Bank), "Compensation bypasses the debit as well as vessel limits.");
        await server.WaitAssertion(() =>
        {
            var clone = e.SpawnEntity(null, world.GridCoords);
            var identity = e.EnsureComponent<RecoveryShipIdentityComponent>(clone);
            identity.Identity = ships[0]; identity.Account = session.UserId.UserId; identity.Profile = account.Profile;
            e.DeleteEntity(clone);
        });
        await pair.RunTicksSync(4);
        Assert.That((await db.GetCrashShipsAsync(scope, recovery.RunIdentity, session.UserId.UserId, [])).Length, Is.EqualTo(2),
            "Deleting a temporary parking/appraisal allocation with a copied identity cannot revoke the live ship.");
        await server.WaitAssertion(() => e.DeleteEntity(e.EntityQuery<RecoveryShipIdentityComponent>(true).Single(c => c.Identity == ships[0]).Owner));
        await PoolManager.WaitUntil(server, async () =>
            (await db.GetCrashShipsAsync(scope, recovery.RunIdentity, session.UserId.UserId, [])).All(m => m.Identity != ships[0]), 1800);
        EntityUid sold = default, preserved = default;
        await server.WaitAssertion(() =>
        {
            var source = e.EntityQuery<RecoveryShipIdentityComponent>(true).Single(c => c.Identity == ships[1]); sold = source.Owner;
            var port = e.SpawnEntity("AirlockShuttle", world.GridCoords);
            var other = e.SpawnEntity("AirlockShuttle", new EntityCoordinates(sold, .5f, .5f));
            e.System<DockingSystem>().Dock((port, e.GetComponent<DockingComponent>(port)), (other, e.GetComponent<DockingComponent>(other)));
            // The one-tile fixture has no spare floor around its synthetic port. It is a
            // docking witness, so prevent its collider from pushing preserved cargo into space.
            e.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>().SetCanCollide(port, false);
            preserved = e.SpawnEntity("WeaponTurretCharon", new EntityCoordinates(sold, .5f, .5f));
            e.EnsureComponent<ShipyardSellConditionComponent>(preserved).PreserveOnSale = true;
            e.EnsureComponent<BankAccountComponent>(actor);
            var card = source.DeedCard!.Value;
            Assert.That(e.System<SharedContainerSystem>().Insert(card, e.GetComponent<ShipyardConsoleComponent>(console).TargetIdSlot.ContainerSlot!), Is.True);
            e.EventBus.RaiseLocalEvent(console, new ShipyardConsoleSellMessage { Actor = actor, UiKey = ShipyardConsoleUiKey.Expedition });
            e.EventBus.RaiseLocalEvent(console, new ShipyardConsoleSellMessage { Actor = actor, UiKey = ShipyardConsoleUiKey.Expedition });
            var sales = (IDictionary)typeof(ShipyardSystem).GetField("_crashSales", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(e.System<ShipyardSystem>())!;
            Assert.That(sales.Count, Is.EqualTo(1), "A repeated sale message cannot reserve/pay a second operation.");
            var work = sales[sold]!;
            // Do the first normal reservation step before simulating an intentionally distant
            // synthetic weld; a real docking configuration already aligns both ports.
            Assert.That(((IEnumerator<bool>)work.GetType().GetField("Steps")!.GetValue(work)!).MoveNext(), Is.True);
        });
        var saleDeadline = Stopwatch.StartNew(); var soldGone = false;
        while (!soldGone && saleDeadline.Elapsed < TimeSpan.FromSeconds(60))
        {
            await pair.RunTicksSync(1); await server.WaitAssertion(() => soldGone = !e.EntityExists(sold)); await Task.Delay(1);
        }
        Assert.That(soldGone, Is.True, "Acknowledged sale must budget-delete the source only after model revocation.");
        Assert.That(await db.GetCrashShipsAsync(scope, recovery.RunIdentity, session.UserId.UserId, []), Is.Empty);
        await server.WaitAssertion(() =>
        {
            Assert.That(e.EntityExists(preserved), Is.True);
            Assert.That(e.GetComponent<TransformComponent>(preserved).GridUid, Is.EqualTo(world.Grid.Owner));
            Assert.That(e.HasComponent<Content.Server.RequiresGrid.RequiresGridComponent>(preserved), Is.True);
        });
        await recovery.CloseNormally(); await recovery.StopWorker();
        await pair.CleanReturnAsync();
    }
}
