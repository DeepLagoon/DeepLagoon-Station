using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;

namespace Content.Server._DeepLagoon.CrashRecovery;

public sealed partial class CrashRecoverySystem
{
    private static Task BootCompletionFence(Task boot)
    {
        // The returned task has no reference back to boot or its result. A continuation on
        // the source transfers completion only; failed boots still unblock normal shutdown.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = boot.ContinueWith(static (finished, state) =>
        {
            _ = finished.Exception;
            ((TaskCompletionSource) state!).TrySetResult();
        }, completion, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return completion.Task;
    }

    private static Dictionary<(Guid User, int Profile), Guid[]> BuildRefundIndex(RecoveryIncident incident)
    {
        // Equivalent to Refundable for each receipt, without scanning every snapshot per purchase.
        var blockedPurchases = new HashSet<Guid>();
        var blockedProducts = new HashSet<Guid>();
        foreach (var asset in incident.Assets)
        {
            if (asset.Location == RecoveryLocation.Loose) continue;
            blockedPurchases.Add(asset.Purchase);
            blockedProducts.Add(asset.Identity);
        }
        var refunds = new Dictionary<(Guid User, int Profile), List<Guid>>();
        foreach (var purchase in incident.Purchases)
        {
            if (purchase.State != "paid" || purchase.Amount <= 0 || blockedPurchases.Contains(purchase.Identity)
                || purchase.Products.Any(blockedProducts.Contains)) continue;
            var owner = (purchase.User, purchase.Profile);
            if (!refunds.TryGetValue(owner, out var ids)) refunds[owner] = ids = new();
            ids.Add(purchase.Identity);
        }
        return refunds.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }

    private static void ReleasePreparedPayload(Bundle bundle)
    {
        // Preparation has materialized the graph and computed the immutable claim IDs/refunds.
        // Keeping an incident here also keeps every other player's YAML in that round alive.
        // The durable journal remains authoritative; subsequent claims need only the run identity.
        bundle.Incident = new(bundle.Incident.Run, [], []);
        bundle.Assets = [];
    }

    private static void ReleaseFinishedPayload(Bundle bundle)
    {
        ReleasePreparedPayload(bundle);
        // Retain the small Failed/Queued tombstone used by in-process delivery deduplication.
        // Replace collections so a large completed claim's backing arrays can also be collected.
        bundle.Entities = new();
        bundle.Roots = new();
        bundle.Claim = null;
        bundle.Acknowledgement = null;
        bundle.AssetIds = [];
        bundle.DefaultItems = [];
        bundle.Refunds = [];
        bundle.Body = default;
        bundle.Crate = null;
    }

    public void CollectMemoryDiagnostics(Action<string, long> add)
    {
        add("recovery.tracked_assets", _assets.Count);
        add("recovery.tracked_entities", _tracked.Count);
        add("recovery.bundle_headers", _bundles.Count);
        add("recovery.restore_queue", _restore.Count);
        add("recovery.delivery_queue", _deliveries.Count);
        add("recovery.pending_states", _pending.Count);
        add("recovery.atomic_batches", _atomic.Count);
        add("recovery.in_flight_assets", _inFlight.Length);
        add("recovery.profile_lookups", _profiles.Count);
    }
}
