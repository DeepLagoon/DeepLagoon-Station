using System.Linq;
using System.Numerics;
using Content.Shared._DeepLagoon.Performance;

namespace Content.Server._DeepLagoon.Diagnostics;

/// <summary>
/// A bit per live UID in 4096-ID pages. No references to entities, no snapshot of the
/// entity set, no enumerator invalidated by edits. Empty pages are released immediately.
/// </summary>
internal sealed class CensusIndex
{
    private const int PageShift = 12;
    private const int PageMask = (1 << PageShift) - 1;
    private sealed class Page
    {
        public readonly ulong[] Bits = new ulong[1 << (PageShift - 6)];
        public int Count;
    }

    private readonly Dictionary<int, Page> _pages = new();
    public int LastId { get; private set; }

    public void Add(int id)
    {
        var index = id >> PageShift;
        if (!_pages.TryGetValue(index, out var page))
            _pages.Add(index, page = new Page());

        ref var word = ref page.Bits[(id & PageMask) >> 6];
        var bit = 1UL << (id & 63);
        if ((word & bit) == 0)
        {
            word |= bit;
            page.Count++;
            LastId = Math.Max(LastId, id);
        }
    }

    public void Remove(int id)
    {
        var index = id >> PageShift;
        if (!_pages.TryGetValue(index, out var page))
            return;

        ref var word = ref page.Bits[(id & PageMask) >> 6];
        var bit = 1UL << (id & 63);
        if ((word & bit) == 0)
            return;
        word &= ~bit;
        if (--page.Count == 0)
            _pages.Remove(index);
    }

    // One probe is one entity, one empty word or one empty page. Holes count
    // towards the work limit too, including after years of allocated IDs.
    public EntityUid Probe(ref long cursor, int lastId)
    {
        var id = (int)cursor;
        if (!_pages.TryGetValue(id >> PageShift, out var page))
        {
            cursor = (cursor | PageMask) + 1;
            return EntityUid.Invalid;
        }
        var bits = page.Bits[(id & PageMask) >> 6] & (ulong.MaxValue << (id & 63));
        if (bits == 0)
        {
            cursor = (cursor | 63) + 1;
            return EntityUid.Invalid;
        }
        var next = (id & ~63) + BitOperations.TrailingZeroCount(bits);
        cursor = (long)next + 1;
        return next <= lastId ? new EntityUid(next) : EntityUid.Invalid;
    }
}

/// <summary>Owned by the simulation thread until handed to the ranking worker. Only value data and strings.</summary>
internal sealed class PerformanceWorldCensus
{
    internal const int Leaders = 8;
    private sealed class Counts(string name, string? deferred)
    {
        public readonly string Name = name;
        public readonly string? Deferred = deferred;
        public int Entities;
        public int Physics;
        public int Awake;
        public long Ends;

        public void Add(bool physics, bool awake, int ends)
        {
            Entities++;
            if (physics) Physics++;
            if (awake) Awake++;
            Ends += ends;
        }
    }

    private sealed class Group<T>(int limit) where T : notnull
    {
        private readonly Dictionary<T, Counts> _rows = new();
        private bool _limited;

        public void Add(T key, bool physics, bool awake, int ends, Func<T, (string Name, string? Deferred)> describe)
        {
            if (!_rows.TryGetValue(key, out var row))
            {
                if (_rows.Count == limit)
                {
                    _limited = true;
                    return;
                }
                var (name, reason) = describe(key);
                _rows.Add(key, row = new Counts(name, reason));
            }
            row.Add(physics, awake, ends);
        }

        public void Clear()
        {
            _rows.Clear();
            _limited = false;
        }

        private readonly record struct Candidate(Counts? Current, Counts? Previous)
        {
            public int Size => Current?.Entities ?? 0;
            public int Delta => Size - (Previous?.Entities ?? 0);
        }

        // Rank each dimension independently. Retain decreases even when the last
        // entity of a group disappeared. Never infer removals from a truncated scan.
        public PerformanceWorldGroup Rank(Group<T>? previous)
        {
            var compare = previous != null && !previous._limited && !_limited;
            var size = new PriorityQueue<Candidate, long>();
            var growth = new PriorityQueue<Candidate, long>();
            var loss = new PriorityQueue<Candidate, long>();
            var contacts = new PriorityQueue<Candidate, long>();
            var awake = new PriorityQueue<Candidate, long>();
            var deferred = new PriorityQueue<Candidate, long>();

            static void Keep(PriorityQueue<Candidate, long> queue, Candidate item, long score)
            {
                if (score <= 0) return;
                if (queue.Count < Leaders) queue.Enqueue(item, score);
                else queue.EnqueueDequeue(item, score);
            }

            foreach (var (key, row) in _rows)
            {
                var item = new Candidate(row, compare ? previous!._rows.GetValueOrDefault(key) : null);
                Keep(size, item, row.Entities);
                Keep(contacts, item, row.Ends);
                Keep(awake, item, row.Awake);
                if (row.Deferred != null)
                    Keep(deferred, item, row.Entities);
                if (!compare) continue;
                Keep(growth, item, item.Delta);
                Keep(loss, item, -item.Delta);
            }

            if (compare)
                foreach (var (key, row) in previous!._rows)
                    if (!_rows.ContainsKey(key))
                        Keep(loss, new Candidate(null, row), row.Entities);

            var selected = new HashSet<Candidate>();
            foreach (var queue in new[] { size, growth, loss, contacts, awake, deferred })
                foreach (var item in queue.UnorderedItems)
                    selected.Add(item.Element);

            var result = selected.Select(item =>
            {
                var name = (item.Current ?? item.Previous!).Name;
                if (name.Length > 80)
                    name = name[..(char.IsHighSurrogate(name[78]) ? 78 : 79)] + "…";
                return new PerformanceWorldRow(name, item.Size, compare ? item.Delta : null,
                    item.Current?.Physics ?? 0, item.Current?.Awake ?? 0, item.Current?.Ends ?? 0, item.Current?.Deferred);
            }).OrderByDescending(row => row.Entities).ThenBy(row => row.Name, StringComparer.Ordinal).ToArray();
            return new PerformanceWorldGroup(_rows.Count, _limited, result);
        }
    }

    private readonly Group<EntityUid> _maps = new(2048);
    private readonly Group<EntityUid> _grids = new(16384);
    private readonly Group<string> _prototypes = new(32768);
    private int _count;
    public double Started;
    public double Finished;
    public int AtStart;
    public int AtEnd;

    public void Add(EntityUid map, EntityUid grid, string prototype, bool physics, bool awake, int ends,
        Func<EntityUid, (string, string?)> describe)
    {
        _count++;
        _maps.Add(map, physics, awake, ends, describe);
        _grids.Add(grid, physics, awake, ends, describe);
        _prototypes.Add(prototype, physics, awake, ends, static id => (id, null));
    }

    public PerformanceWorldSnapshot Rank(PerformanceWorldCensus? previous) =>
        new(Started, Finished, previous?.Finished, _count, AtStart, AtEnd,
            _maps.Rank(previous?._maps), _grids.Rank(previous?._grids), _prototypes.Rank(previous?._prototypes));

    public void Clear()
    {
        _count = 0;
        _maps.Clear();
        _grids.Clear();
        _prototypes.Clear();
    }
}
