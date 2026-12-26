using Content.Shared._DeepLagoon.Reconstruction;

namespace Content.Server._DeepLagoon.Reconstruction;

/// <summary>
/// Tick-thread index of observed entities. Dense runs of IDs need one byte per entity.
/// Growing the index or clearing a round touches the directory of pages, not every entity.
/// </summary>
internal sealed class TraceShapes
{
    private const int Shift = 10;
    private const int Size = 1 << Shift;

    private sealed class Page
    {
        public readonly byte[] Shapes = new byte[Size];
        public int Used;
    }

    private readonly Dictionary<int, Page> _pages = new();
    public int Count { get; private set; }

    private byte Slot(EntityUid uid) => _pages.TryGetValue(uid.Id >> Shift, out var page)
        ? page.Shapes[uid.Id & (Size - 1)] : (byte)0;

    public bool ContainsKey(EntityUid uid) => Slot(uid) != 0;

    public bool TryGetValue(EntityUid uid, out TraceShape shape)
    {
        var slot = Slot(uid);
        shape = slot == 0 ? TraceShape.Unknown : (TraceShape)(slot - 1);
        return slot != 0;
    }

    public TraceShape GetValueOrDefault(EntityUid uid) => TryGetValue(uid, out var shape) ? shape : TraceShape.Unknown;

    // Zero denotes an empty slot. Even an explicitly recorded Unknown is distinguishable.
    public bool Set(EntityUid uid, TraceShape shape)
    {
        var key = uid.Id >> Shift;
        if (!_pages.TryGetValue(key, out var page)) _pages.Add(key, page = new());
        ref var slot = ref page.Shapes[uid.Id & (Size - 1)];
        var first = slot == 0;
        slot = checked((byte)((int)shape + 1));
        if (first)
        {
            page.Used++;
            Count++;
        }
        return first;
    }

    public bool Remove(EntityUid uid)
    {
        var key = uid.Id >> Shift;
        if (!_pages.TryGetValue(key, out var page)) return false;
        ref var slot = ref page.Shapes[uid.Id & (Size - 1)];
        if (slot == 0) return false;
        slot = 0;
        Count--;
        if (--page.Used == 0) _pages.Remove(key);
        return true;
    }

    public void Clear()
    {
        _pages.Clear();
        Count = 0;
    }
}
