using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Server.Research.Disk;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Shared._DeepLagoon.Apartments;
using Content.Shared.Storage;
using Robust.Shared.GameObjects;
using Moq;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CrashRecoveryStartupIntegrationTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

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
                    It.IsAny<int>(), It.IsAny<Guid[]>(), It.IsAny<Guid[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid[]>()))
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
            process.Invoke(recovery, null);
            Assert.That(calls, Is.EqualTo(1));
            }
            finally
            {
                database.SetValue(recovery, original);
                queue.GetType().GetMethod("Clear")!.Invoke(queue, null);
            }
        });
        await pair.CleanReturnAsync();
    }
}
