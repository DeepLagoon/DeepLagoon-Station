using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Server.Research.Disk;
using Content.Server.GameTicking;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Shared._DeepLagoon.Apartments;
using Content.Shared.Storage;
using Content.Shared.GameTicking;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;
using Moq;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CrashRecoveryStartupIntegrationTests : PersonalStorageServerTest
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCase("startup", false)]
    [TestCase("post-round", true)]
    [TestCase("immediate-restart", true)]
    public Task OnlyActualRoundCompletionCancelsOutstandingCompensation(string lifecycle, bool completed)
        => AssertRoundCompletion(lifecycle, completed, insurance: true);

    [Test]
    public Task WarehouseJournalClosesAtNormalRoundCompletionWithInsuranceDisabled()
        => AssertRoundCompletion("post-round", completed: true, insurance: false);

    private async Task AssertRoundCompletion(string lifecycle, bool completed, bool insurance)
    {
        var (server, _) = await StartStorageServer();
        var scope = "test" + Guid.NewGuid().ToString("N");
        var recovery = server.EntMan.System<CrashRecoverySystem>();
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(RecoveryCVars.Scope, scope);
            server.CfgMan.SetCVar(RecoveryCVars.Enabled, insurance);
        });
        await PoolManager.WaitUntil(server, () => recovery.Ready, 600);
        var run = recovery.RunIdentity;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            if (lifecycle != "startup")
                e.EventBus.RaiseEvent(EventSource.Local, new GameRunLevelChangedEvent(GameRunLevel.PreRoundLobby, GameRunLevel.InRound));
            if (lifecycle == "post-round")
                e.EventBus.RaiseEvent(EventSource.Local, new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PostRound));
            if (lifecycle == "immediate-restart")
                e.EventBus.RaiseEvent(EventSource.Local, new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PreRoundLobby));
            e.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
            var tasks = server.ResolveDependency<ITaskManager>();
            tasks.BlockWaitOnTask(recovery.CloseNormally());
            var read = server.ResolveDependency<IServerDbManager>().ReadCrashRecovery(scope, run);
            tasks.BlockWaitOnTask(read);
            var incident = read.GetAwaiter().GetResult();
            Assert.That(incident.Run.State, Is.EqualTo("closed"));
            Assert.That(incident.Run.RoundCompleted, Is.EqualTo(completed));
        });
        await recovery.StopWorker();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RoundCompletionSurvivesAPendingStopOrFailedClose(bool failedClose)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true, Connected = false });
        var scope = "test" + Guid.NewGuid().ToString("N");
        var recovery = pair.Server.EntMan.System<CrashRecoverySystem>();
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Scope, scope);
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Enabled, true);
        });
        await PoolManager.WaitUntil(pair.Server, () => recovery.Ready, 600);
        await pair.Server.WaitAssertion(() =>
        {
            var database = typeof(CrashRecoverySystem).GetField("_db", Private)!;
            var original = (IServerDbManager) database.GetValue(recovery)!;
            var pending = new TaskCompletionSource();
            var calls = new System.Collections.Generic.List<bool>();
            var mock = new Mock<IServerDbManager>();
            mock.Setup(db => db.CloseCrashRecovery(scope, recovery.RunIdentity, It.IsAny<bool>()))
                .Returns((string _, Guid _, bool endRound) =>
                {
                    calls.Add(endRound);
                    return calls.Count > 1 ? Task.CompletedTask : failedClose
                        ? Task.FromException(new InvalidOperationException("temporary database failure")) : pending.Task;
                });
            database.SetValue(recovery, mock.Object);
            var tasks = pair.Server.ResolveDependency<ITaskManager>();
            try
            {
                if (failedClose)
                {
                    Assert.ThrowsAsync<InvalidOperationException>(() => recovery.CloseNormally(endRound: true));
                    tasks.BlockWaitOnTask(recovery.CloseNormally());
                    Assert.That(calls, Is.EqualTo(new[] { true, true }));
                }
                else
                {
                    _ = recovery.CloseNormally();
                    var completion = recovery.CloseNormally(endRound: true);
                    Assert.That(completion.IsCompleted, Is.False);
                    pending.SetResult();
                    tasks.BlockWaitOnTask(completion);
                    Assert.That(calls, Is.EqualTo(new[] { false, true }));
                }
            }
            finally
            {
                database.SetValue(recovery, original);
                tasks.BlockWaitOnTask(original.CloseCrashRecovery(scope, recovery.RunIdentity, endRound: true));
            }
        });
        await recovery.StopWorker();
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OfflineOwnersMultipleRootsPrepareIncrementallyWithoutConsumingTheIncident()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true, Connected = false });
        CrashRecoverySystem recovery = default!;
        var user = Guid.NewGuid(); var run = Guid.NewGuid();
        var bag = Guid.NewGuid(); var disk = Guid.NewGuid(); var loose = Guid.NewGuid(); var fallback = Guid.NewGuid();
        var generic = Guid.NewGuid(); var detachedOrgan = Guid.NewGuid();
        var assets = new[]
        {
            new RecoveryAsset(bag, 1, user, 123, 1, "ClothingBackpack", RecoveryLocation.Carried, null, [],
                "uid: 1\ncomponents:\n- type: ContainerContainer\n  containers:\n    storagebase: !type:Container\n      ents: [2]\n"),
            new RecoveryAsset(disk, 1, user, 123, 2, "ResearchDisk", RecoveryLocation.Carried, bag, ["storagebase"],
                "uid: 2\ncomponents:\n- type: ResearchDisk\n  points: 47382\n"),
            new RecoveryAsset(loose, 1, user, 123, 3, "Pen", RecoveryLocation.Carried, null, [], "uid: 3\ncomponents: []\n"),
            new RecoveryAsset(fallback, 1, user, 123, 4, "SignalTrigger", RecoveryLocation.Carried, null, [], ""),
            new RecoveryAsset(generic, 1, user, 123, 5, "", RecoveryLocation.Carried, null, [], "uid: 5\ncomponents:\n- type: Item\n"),
            new RecoveryAsset(detachedOrgan, 1, user, 123, 6, "OrganSpaceAnimalHeart", RecoveryLocation.Carried, null, [],
                "uid: 6\nmapInit: true\ncomponents:\n- type: Organ\n  body: invalid\n  originalBody: invalid\n- type: Metabolizer\n  nextUpdate: 0.9526364\n"),
        };
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Scope, "test" + Guid.NewGuid().ToString("N"));
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Enabled, true);
            recovery = pair.Server.EntMan.System<CrashRecoverySystem>();
        });
        await PoolManager.WaitUntil(pair.Server, () => recovery.Ready, 600);
        await pair.Server.WaitAssertion(() =>
        {
            var prepared = (Array) typeof(CrashRecoverySystem).GetMethod("BuildIncidentBundles", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { new RecoveryBoot([new(new(run, "crashed", DateTime.UtcNow), assets, [])]), new System.Collections.Generic.HashSet<Guid>() })!;
            var bundles = (IList) typeof(CrashRecoverySystem).GetField("_bundles", Private)!.GetValue(recovery)!;
            var queue = typeof(CrashRecoverySystem).GetField("_restore", Private)!.GetValue(recovery)!;
            foreach (var bundle in prepared)
            {
                bundles.Add(bundle);
                queue.GetType().GetMethod("Enqueue")!.Invoke(queue, new[] { bundle });
            }
            Assert.That(recovery.Ready, Is.False);
        });
        await PoolManager.WaitUntil(pair.Server, () => recovery.Ready, 1800);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var restored = e.EntityQuery<RecoveryIdentityComponent>(includePaused: true).Where(identity => assets.Any(asset => asset.Identity == identity.Identity))
                .ToDictionary(identity => identity.Identity, identity => identity.Owner);
            Assert.That(restored.Keys, Is.EquivalentTo(assets.Select(asset => asset.Identity)));
            Assert.That(e.GetComponent<ResearchDiskComponent>(restored[disk]).Points, Is.EqualTo(47382));
            Assert.That(e.GetComponent<StorageComponent>(restored[bag]).Container.ContainedEntities, Does.Contain(restored[disk]));
            Assert.That(e.GetComponent<TransformComponent>(restored[bag]).ParentUid,
                Is.EqualTo(e.GetComponent<TransformComponent>(restored[loose]).ParentUid));
            Assert.That(e.GetComponent<MetaDataComponent>(restored[loose]).EntityPaused, Is.True);
            var bundles = (IList) typeof(CrashRecoverySystem).GetField("_bundles", Private)!.GetValue(recovery)!;
            Assert.That(bundles[0]!.GetType().GetField("Claim")!.GetValue(bundles[0]), Is.Null,
                "Preparing an offline owner's inventory must never acknowledge its entitlement.");
            // A crash between a virtual-storage debit and publication must preserve nested contents too.
            var bridge = recovery.CaptureExternalDelivery(user, 123, new[] { restored[bag], restored[disk] })!;
            Assert.That(recovery.TryLoadRecoveryEntities(bridge.Assets, out var reloaded), Is.True);
            var restoredBag = reloaded!.Entities.Single(uid => e.HasComponent<StorageComponent>(uid));
            var nested = e.GetComponent<StorageComponent>(restoredBag).Container.ContainedEntities;
            Assert.That(nested, Has.Count.EqualTo(1));
            Assert.That(e.GetComponent<ResearchDiskComponent>(nested.Single()).Points, Is.EqualTo(47382));
        });
        await recovery.CloseNormally(); await recovery.StopWorker();
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ApartmentAndElevatorHoldCompensationBeforeTheDurableClaim()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true, Connected = false });
        var map = await pair.CreateTestMap();
        var startupRecovery = pair.Server.EntMan.System<CrashRecoverySystem>();
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Scope, "test" + Guid.NewGuid().ToString("N"));
            pair.Server.CfgMan.SetCVar(RecoveryCVars.Enabled, true);
        });
        await PoolManager.WaitUntil(pair.Server, () => startupRecovery.Ready, 3600);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var recovery = e.System<CrashRecoverySystem>();
            var body = e.SpawnEntity("MobHumanDummy", map.GridCoords);
            var user = Guid.NewGuid();
            var prepared = (Array) typeof(CrashRecoverySystem).GetMethod("BuildIncidentBundles", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { new RecoveryBoot([new(new(Guid.NewGuid(), "crashed", DateTime.UtcNow),
                    [new(Guid.NewGuid(), 1, user, 123, 1, "Pen", RecoveryLocation.Carried, null, [], "uid: 1\ncomponents: []\n")], [])]),
                    new System.Collections.Generic.HashSet<Guid>() })!;
            var bundle = prepared.GetValue(0)!;
            bundle.GetType().GetField("Body")!.SetValue(bundle, body);
            var queue = typeof(CrashRecoverySystem).GetField("_deliveries", Private)!.GetValue(recovery)!;
            queue.GetType().GetMethod("Enqueue")!.Invoke(queue, new[] { bundle });
            var process = typeof(CrashRecoverySystem).GetMethod("ProcessDelivery", Private)!;
            var database = typeof(CrashRecoverySystem).GetField("_db", Private)!;
            var original = database.GetValue(recovery);
            var calls = 0;
            var mock = new Mock<IServerDbManager>();
            mock.Setup(db => db.ClaimCrashRecovery(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(),
                    It.IsAny<int>(), It.IsAny<Guid[]>(), It.IsAny<Guid[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid[]>(), It.IsAny<bool>()))
                .Returns(() => { calls++; return Task.FromResult(new RecoveryClaim(0, [])); });
            database.SetValue(recovery, mock.Object);
            try
            {
            e.EnsureComponent<ApartmentResidentComponent>(body);
            process.Invoke(recovery, null);
            Assert.That(calls, Is.Zero, "Apartment gear replacement must happen before any durable claim.");
            e.RemoveComponent<ApartmentResidentComponent>(body);
            e.EnsureComponent<ApartmentTripPendingComponent>(body);
            process.Invoke(recovery, null);
            Assert.That(calls, Is.Zero, "Transit has not finished restoring the apartment escrow yet.");
            e.RemoveComponent<ApartmentTripPendingComponent>(body);
            e.EnsureComponent<Content.Server._DeepLagoon.Apartments.ApartmentHubComponent>(map.Grid.Owner);
            process.Invoke(recovery, null);
            Assert.That(calls, Is.Zero, "Leaving the apartment for its hub must not publish the saved gear yet.");
            e.RemoveComponent<Content.Server._DeepLagoon.Apartments.ApartmentHubComponent>(map.Grid.Owner);
            process.Invoke(recovery, null);
            Assert.That(calls, Is.EqualTo(1));
            }
            finally
            {
                database.SetValue(recovery, original);
                queue.GetType().GetMethod("Clear")!.Invoke(queue, null);
            }
        });
        await startupRecovery.CloseNormally();
        await startupRecovery.StopWorker();
        await pair.CleanReturnAsync();
    }
}
