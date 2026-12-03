using Content.Shared.Decals;
using Content.Shared.GameTicking;
using Robust.Shared.Network;
using Robust.Shared.Timing;
using static Content.Shared.Decals.DecalGridComponent;

namespace Content.Client.Decals;

public sealed partial class DecalSystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IClientNetManager _netManager = default!;

    private const int MaxPendingGrids = 128;
    private const int MaxPendingChunks = 4096;
    private const int MaxPendingDecals = 131072;
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromSeconds(10);
    private readonly Dictionary<NetEntity, PendingGrid> _pendingChunks = new();
    private readonly List<NetEntity> _finishedPending = new();
    private int _pendingChunkCount;
    private int _pendingDecalCount;
    private bool _needsResync;
    private TimeSpan _nextResync;

    private sealed class PendingGrid(TimeSpan expires)
    {
        public readonly Dictionary<Vector2i, DecalChunk> Chunks = new();
        public readonly TimeSpan Expires = expires;
    }

    private void InitializePendingChunks()
    {
        SubscribeLocalEvent<DecalGridComponent, ComponentRemove>(OnGridRemoved);
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(_ => ClearPendingChunks());
    }

    private void OnGridRemoved(EntityUid uid, DecalGridComponent component, ComponentRemove args)
    {
        ForgetPendingChunks(GetNetEntity(uid));
    }

    private void ClearPendingChunks()
    {
        _pendingChunks.Clear();
        _finishedPending.Clear();
        _pendingChunkCount = 0;
        _pendingDecalCount = 0;
        _needsResync = false;
        _nextResync = TimeSpan.Zero;
    }

    private void QueuePendingChunks(NetEntity grid, Dictionary<Vector2i, DecalChunk> chunks)
    {
        if (!grid.Valid)
            return;
        if (!_pendingChunks.TryGetValue(grid, out var pending))
        {
            if (_pendingChunks.Count >= MaxPendingGrids)
            {
                _needsResync = true;
                return;
            }
            pending = new PendingGrid(_timing.RealTime + PendingLifetime);
            _pendingChunks.Add(grid, pending);
        }
        foreach (var (index, chunk) in chunks)
        {
            pending.Chunks.TryGetValue(index, out var previous);
            var change = chunk.Decals.Count - (previous?.Decals.Count ?? 0);
            if (_pendingDecalCount + change > MaxPendingDecals)
            {
                _needsResync = true;
                continue;
            }
            if (previous == null)
            {
                if (_pendingChunkCount >= MaxPendingChunks)
                {
                    _needsResync = true;
                    continue;
                }
                _pendingChunkCount++;
            }
            _pendingDecalCount += change;
            pending.Chunks[index] = chunk;
        }
    }

    private void ForgetPendingChunks(NetEntity grid)
    {
        if (_pendingChunks.Remove(grid, out var pending))
        {
            _pendingChunkCount -= pending.Chunks.Count;
            foreach (var chunk in pending.Chunks.Values)
                _pendingDecalCount -= chunk.Decals.Count;
        }
    }

    private void RemovePendingChunks(NetEntity grid, IEnumerable<Vector2i> indices)
    {
        if (!_pendingChunks.TryGetValue(grid, out var pending))
            return;
        foreach (var index in indices)
        {
            if (pending.Chunks.Remove(index, out var chunk))
            {
                _pendingChunkCount--;
                _pendingDecalCount -= chunk.Decals.Count;
            }
        }
        if (pending.Chunks.Count == 0)
            _pendingChunks.Remove(grid);
    }

    private void ApplyPendingChunks(NetEntity grid, EntityUid uid, DecalGridComponent component)
    {
        if (!_pendingChunks.Remove(grid, out var pending))
            return;
        _pendingChunkCount -= pending.Chunks.Count;
        foreach (var chunk in pending.Chunks.Values)
            _pendingDecalCount -= chunk.Decals.Count;
        UpdateChunks(uid, component, pending.Chunks);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (!_netManager.IsConnected)
        {
            ClearPendingChunks();
            return;
        }
        _finishedPending.Clear();
        foreach (var (grid, pending) in _pendingChunks)
        {
            if (TryGetEntity(grid, out var uid) && TryComp(uid, out DecalGridComponent? component))
            {
                UpdateChunks(uid.Value, component, pending.Chunks);
                _finishedPending.Add(grid);
            }
            else if (_timing.RealTime >= pending.Expires)
            {
                _needsResync = true;
                _finishedPending.Add(grid);
            }
        }
        foreach (var grid in _finishedPending)
            ForgetPendingChunks(grid);

        if (_needsResync && _timing.RealTime >= _nextResync)
        {
            _needsResync = false;
            _nextResync = _timing.RealTime + TimeSpan.FromSeconds(1);
            RaiseNetworkEvent(new RequestDecalChunkResyncEvent());
        }
    }
}
