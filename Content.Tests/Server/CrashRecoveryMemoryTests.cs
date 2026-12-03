using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server.Database;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Server;

[TestFixture, NonParallelizable]
public sealed class CrashRecoveryMemoryTests
{
    private static Task CompletionFence(Task boot) => (Task) typeof(CrashRecoverySystem)
        .GetMethod("BootCompletionFence", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { boot })!;

    [TestCase("success"), TestCase("failure"), TestCase("cancelled")]
    public async Task ShutdownFenceWaitsForPendingBootAndUnblocksForEveryOutcome(string outcome)
    {
        var boot = new TaskCompletionSource<RecoveryBoot>();
        var fence = CompletionFence(boot.Task);
        Assert.That(fence.IsCompleted, Is.False);
        if (outcome == "success") boot.SetResult(new([]));
        else if (outcome == "failure") boot.SetException(new InvalidOperationException("Database unavailable"));
        else boot.SetCanceled();
        await fence.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(fence.IsCompletedSuccessfully, Is.True, "Normal shutdown must still close a failed boot's run.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (object Target, WeakReference Payload) CompletedSignalTarget()
    {
        var snapshot = new string('s', 1024 * 1024);
        var boot = Task.FromResult(new RecoveryBoot([new(new(Guid.NewGuid(), "crashed", DateTime.UtcNow),
            [Asset(snapshot)], [])]));
        var targetType = typeof(CrashRecoverySystem).GetNestedType("SignalTarget", BindingFlags.NonPublic)!;
        var target = Activator.CreateInstance(targetType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new object[] { "main", Guid.NewGuid(), boot }, null)!;
        return (target, new WeakReference(snapshot));
    }

    [Test]
    public void ShutdownTargetDoesNotRetainCompletedBootSnapshots()
    {
        var state = CompletedSignalTarget();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.That(state.Payload.IsAlive, Is.False, "The long-lived shutdown target must hold completion only.");
        var fence = (Task) state.Target.GetType().GetProperty("Boot")!.GetValue(state.Target)!;
        Assert.That(fence.IsCompletedSuccessfully, Is.True);
        GC.KeepAlive(state.Target);
    }

    private static readonly Type BundleType = typeof(CrashRecoverySystem).GetNestedType("Bundle", BindingFlags.NonPublic)!;
    private static object Read(object bundle, string field) => BundleType.GetField(field)!.GetValue(bundle)!;
    private static void Set(object bundle, string field, object value) => BundleType.GetField(field)!.SetValue(bundle, value);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Guid RunIdentity(object bundle) => ((RecoveryIncident) Read(bundle, "Incident")).Run.Identity;
    private static void Release(string method, object bundle) => typeof(CrashRecoverySystem)
        .GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new[] { bundle });
    private static object Bundle(RecoveryIncident incident, RecoveryAsset[] assets) => Activator.CreateInstance(
        BundleType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
        new object[] { incident, Guid.NewGuid(), 7, assets }, null)!;
    private static RecoveryAsset Asset(string data) => new(Guid.NewGuid(), 1, Guid.NewGuid(), 7, 1,
        "ResearchDisk", RecoveryLocation.Carried, null, [], data);

    [Test]
    public void CompactRefundIndexMatchesLedgerPolicyAcrossOwnersAndProductStates()
    {
        var user = Guid.NewGuid(); var stranger = Guid.NewGuid();
        var receipts = Enumerable.Range(0, 9).Select(i => new RecoveryPurchase(Guid.NewGuid(),
            i % 2 == 0 ? user : stranger, i % 3, 100, [Guid.NewGuid()])).ToArray();
        receipts[7] = receipts[7] with { State = "refunded" };
        receipts[8] = receipts[8] with { Amount = 0 };
        var assets = Enum.GetValues<RecoveryLocation>().Select((location, i) => Asset("payload") with
        {
            Identity = receipts[i].Products[0], Purchase = i % 2 == 0 ? receipts[i].Identity : Guid.Empty,
            User = stranger, Location = location,
        }).ToArray();
        var incident = new RecoveryIncident(new(Guid.NewGuid(), "crashed", DateTime.UtcNow), assets, receipts);
        var actual = (Dictionary<(Guid User, int Profile), Guid[]>) typeof(CrashRecoverySystem)
            .GetMethod("BuildRefundIndex", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new[] { incident })!;
        var expected = receipts.Where(purchase => CrashRecoveryOperations.Refundable(purchase, assets))
            .GroupBy(purchase => (purchase.User, purchase.Profile)).ToDictionary(group => group.Key,
                group => group.Select(purchase => purchase.Identity).ToArray());
        Assert.That(actual.Keys, Is.EquivalentTo(expected.Keys));
        foreach (var (owner, ids) in expected) Assert.That(actual[owner], Is.EqualTo(ids));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (object First, object Second, WeakReference Payload) SharedIncident()
    {
        var snapshot = new string('x', 1024 * 1024);
        var assets = new[] { Asset(snapshot) };
        var incident = new RecoveryIncident(new(Guid.NewGuid(), "crashed", DateTime.UtcNow), assets, []);
        return (Bundle(incident, assets), Bundle(incident, assets), new WeakReference(snapshot));
    }

    [Test]
    public void PreparedOwnersReleaseSharedIncidentYamlWithoutLosingClaimIdentity()
    {
        var state = SharedIncident();
        var original = RunIdentity(state.First);
        var ids = new[] { Guid.NewGuid() }; var refunds = new[] { Guid.NewGuid() };
        Set(state.First, "AssetIds", ids); Set(state.First, "Refunds", refunds);
        Release("ReleasePreparedPayload", state.First);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.That(state.Payload.IsAlive, Is.True, "The other unprepared owner still needs the shared snapshot.");
        Release("ReleasePreparedPayload", state.Second);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.Multiple(() =>
        {
            Assert.That(state.Payload.IsAlive, Is.False, "Prepared bundle headers must not root old YAML.");
            Assert.That(RunIdentity(state.First), Is.EqualTo(original));
            Assert.That(Read(state.First, "AssetIds"), Is.SameAs(ids));
            Assert.That(Read(state.First, "Refunds"), Is.SameAs(refunds));
        });
        GC.KeepAlive(state.First); GC.KeepAlive(state.Second);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (object Bundle, WeakReference ClaimPayload, object OldEntities) DeliveredBundle()
    {
        var data = new string('c', 1024 * 1024);
        var assets = new[] { Asset(data) };
        var bundle = Bundle(new(new(Guid.NewGuid(), "crashed", DateTime.UtcNow), assets, []), assets);
        Set(bundle, "Claim", Task.FromResult(new RecoveryClaim(123, assets)));
        Set(bundle, "Roots", new Queue<RecoveryAsset>(assets));
        var entities = new Dictionary<Guid, EntityUid>(8192);
        Set(bundle, "Entities", entities);
        Set(bundle, "Failed", true); Set(bundle, "Queued", true);
        return (bundle, new WeakReference(data), entities);
    }

    [Test]
    public void CompletedDeliveryReleasesTaskPayloadAndLargeCollectionsButKeepsDeduplication()
    {
        var state = DeliveredBundle();
        Release("ReleaseFinishedPayload", state.Bundle);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.Multiple(() =>
        {
            Assert.That(state.ClaimPayload.IsAlive, Is.False);
            Assert.That(Read(state.Bundle, "Entities"), Is.Not.SameAs(state.OldEntities));
            Assert.That(BundleType.GetField("Claim")!.GetValue(state.Bundle), Is.Null);
            Assert.That(Read(state.Bundle, "Failed"), Is.True);
            Assert.That(Read(state.Bundle, "Queued"), Is.True);
        });
        GC.KeepAlive(state.Bundle);
    }
}
