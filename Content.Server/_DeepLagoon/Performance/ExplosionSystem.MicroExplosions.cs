// Adapted from Lua-Frontier/Monolith-DS (a51b8f502a4b4fc7a949eb97a5bbb3f9e9dcdce3).
using Content.Shared._DeepLagoon.Performance;
using Content.Server._DeepLagoon.Reconstruction;
using Content.Shared.Explosion;
using Content.Shared.Tiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Player;

namespace Content.Server.Explosion.EntitySystems;

public sealed partial class ExplosionSystem
{
    private static readonly Vector2i[] MicroOffsets =
    {
        new(0, 0), new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
    };
    private const int MicroMaxPerTick = 40;
    private const int MicroMaxBacklog = 4096;
    private readonly Queue<MicroExplosion> _microQueue = new();
    private readonly HashSet<EntityUid> _microProcessed = new();
    private readonly List<(Vector2i GridIndices, Tile Tile)> _microTiles = new();
    private bool MicroMergeEnabled => _cfg.GetCVar(MonolithPerformanceCVars.ExplosionMerge);

    private readonly record struct MicroExplosion(EntityCoordinates Epicenter, ExplosionPrototype Proto,
        float TotalIntensity, float MaxTileIntensity, float TileBreakScale, int MaxTileBreak,
        bool CanCreateVacuum, EntityUid? Cause, float DamageMultiplier, CombatTraceSystem.Blast Trace);

    private bool TryQueueMicroExplosion(EntityCoordinates epicenter, string typeId, float totalIntensity,
        float slope, float maxTileIntensity, float tileBreakScale, int maxTileBreak, bool canCreateVacuum, EntityUid? cause, float damageMultiplier, EntityUid? user)
    {
        if (!_cfg.GetCVar(MonolithPerformanceCVars.MicroExplosions) || _microQueue.Count >= MicroMaxBacklog
            || !float.IsFinite(totalIntensity) || !float.IsFinite(maxTileIntensity) || !float.IsFinite(slope)
            || totalIntensity <= 0 || slope <= 0 || maxTileIntensity <= 0
            || totalIntensity > _cfg.GetCVar(MonolithPerformanceCVars.MicroExplosionMaxTotal)
            || maxTileIntensity > _cfg.GetCVar(MonolithPerformanceCVars.MicroExplosionMaxTile)
            || !HasComp<MapGridComponent>(epicenter.EntityId)
            || !_prototypeManager.TryIndex<ExplosionPrototype>(typeId, out var type))
            return false;
        _microQueue.Enqueue(new MicroExplosion(epicenter, type, totalIntensity, maxTileIntensity,
            tileBreakScale, maxTileBreak, canCreateVacuum, cause, damageMultiplier, _combatTrace.QueueBlast(cause, user)));
        return true;
    }

    private readonly TileWork _microWork = new();
    private int _microOffset;
    private MapCoordinates? _microPosition;
    private Vector2i _microCenter;
    private float _microCenterIntensity;
    private float _microRingIntensity;
    private float _microModifier;

    private void ClearMicroWork()
    {
        _microPosition = null;
        _microOffset = 0;
        _microProcessed.Clear();
        _microTiles.Clear();
        _microWork.Clear();
    }

    private void ProcessMicroExplosions()
    {
        // Keep the head in the queue until all five offsets finish. Child
        // explosions enqueued by damage events still wait for the next update.
        var deadline = SliceMilliseconds * 0.5;
        var count = Math.Min(_microQueue.Count, MicroMaxPerTick);
        for (var i = 0; i < count && Stopwatch.Elapsed.TotalMilliseconds < deadline; i++)
        {
            var complete = true;
            try
            {
                complete = ApplyMicroExplosion(_microQueue.Peek(), deadline);
                if (!complete)
                    break;
            }
            finally
            {
                if (complete)
                {
                    _microQueue.Dequeue();
                    ClearMicroWork();
                }
            }
        }
    }

    private bool ApplyMicroExplosion(MicroExplosion micro, double deadline)
    {
        var gridUid = micro.Epicenter.EntityId;
        if (TerminatingOrDeleted(gridUid) || !TryComp<MapGridComponent>(gridUid, out var grid)
            || !TryComp<BroadphaseComponent>(gridUid, out var lookup))
            return true;
        if (TryComp<ProtectedGridComponent>(gridUid, out var protectedGrid) && protectedGrid.PreventExplosions)
            return true;
        var mapPos = _microPosition ?? _transformSystem.ToMapCoordinates(micro.Epicenter);
        if (!_map.MapExists(mapPos.MapId) || Transform(gridUid).MapID != mapPos.MapId)
            return true;

        if (_microPosition == null)
        {
            _microPosition = mapPos;
            _combatTrace.Detonated(micro.Trace, micro.Cause, mapPos, micro.Proto.ID, micro.TotalIntensity);
            _microCenter = _map.LocalToTile(gridUid, grid, micro.Epicenter);
            var centerExists = _map.TryGetTileRef(gridUid, grid, _microCenter, out var centerRef) && !centerRef.Tile.IsEmpty;
            _microCenterIntensity = centerExists ? MathF.Min(micro.MaxTileIntensity, micro.TotalIntensity) : 0f;
            _microRingIntensity = MathF.Min(micro.MaxTileIntensity, (micro.TotalIntensity - _microCenterIntensity) / 4f);
            _microModifier = _damageableSystem.UniversalExplosionDamageModifier * _damageableSystem.UniversalAllDamageModifier * micro.DamageMultiplier;
        }

        for (; _microOffset < MicroOffsets.Length; _microOffset++)
        {
            if (TerminatingOrDeleted(gridUid))
                return true;
            if (Stopwatch.Elapsed.TotalMilliseconds >= deadline)
                return false;
            var intensity = _microOffset == 0 ? _microCenterIntensity : _microRingIntensity;
            if (intensity <= 0f)
                continue;
            var tile = _microCenter + MicroOffsets[_microOffset];
            if (!_map.TryGetTileRef(gridUid, grid, tile, out var tileRef) || tileRef.Tile.IsEmpty)
            {
                _microWork.Clear();
                continue;
            }
            var damage = micro.Proto.DamagePerIntensity * (intensity * _microModifier);
            var throwForce = micro.Proto.ThrowEntitiesOnExplosion ? 10 * MathF.Sqrt(intensity) : 0f;
            var canDamageFloor = ExplodeTile(_microWork, deadline, lookup, (gridUid, grid), tile, throwForce, damage, mapPos,
                _microProcessed, micro.Proto.ID, micro.Proto.FireStacks, micro.Proto.Temperature,
                intensity, micro.Cause, micro.Trace, ref _remainingItemThrowsThisTick);
            if (canDamageFloor == null)
                return false;
            _microWork.Clear();
            if (canDamageFloor.Value)
                DamageFloorTile(tileRef, intensity * micro.TileBreakScale, micro.MaxTileBreak, micro.CanCreateVacuum, _microTiles, micro.Proto);
        }
        if (TerminatingOrDeleted(gridUid))
            return true;
        if (_microTiles.Count > 0)
            _map.SetTiles(gridUid, grid, _microTiles);
        _audio.PlayStatic(micro.Proto.SmallSound, Filter.Pvs(mapPos), micro.Epicenter, true, micro.Proto.SmallSound.Params);
        CameraShake(4f, mapPos, micro.TotalIntensity);
        return true;
    }

    private float CombineDistance(QueuedExplosion queued, EntityCoordinates epicenter, float totalIntensity, float distance)
    {
        if (!MicroMergeEnabled || distance <= 0f || queued.Epicenter.EntityId != epicenter.EntityId
            || queued.TotalIntensity + totalIntensity > _cfg.GetCVar(MonolithPerformanceCVars.ExplosionMergeMaxTotal)
            || !HasComp<MapGridComponent>(epicenter.EntityId))
            return distance;
        return MathF.Max(distance, _cfg.GetCVar(MonolithPerformanceCVars.ExplosionMergeDistance));
    }
}
