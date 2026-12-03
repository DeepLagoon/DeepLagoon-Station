using Robust.Shared.GameObjects;

namespace Content.Server._DeepLagoon.Performance;

internal sealed class TickEntityBuckets
{
    private HashSet<EntityUid>[] _buckets = CreateBuckets(1);

    private static HashSet<EntityUid>[] CreateBuckets(int count)
    {
        var buckets = new HashSet<EntityUid>[count];

        for (var i = 0; i < count; i++)
            buckets[i] = new HashSet<EntityUid>();

        return buckets;
    }

    private int GetBucket(EntityUid uid)
    {
        return (int)((uint)uid.Id % (uint)_buckets.Length);
    }

    public void Add(EntityUid uid)
    {
        _buckets[GetBucket(uid)].Add(uid);
    }

    public void Remove(EntityUid uid)
    {
        _buckets[GetBucket(uid)].Remove(uid);
    }

    public void Collect(
        uint tick,
        int period,
        List<EntityUid> result)
    {
        period = Math.Max(1, period);

        // Rebuild only when the tick interval changes.
        if (_buckets.Length != period)
        {
            var oldBuckets = _buckets;

            _buckets = CreateBuckets(period);

            foreach (var bucket in oldBuckets)
            {
                foreach (var uid in bucket)
                    Add(uid);
            }
        }

        result.Clear();

        var index = (int)(tick % (uint)_buckets.Length);

        result.AddRange(_buckets[index]);
    }
}
