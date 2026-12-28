#if !DEEPLAGOON_STOCK_ENGINE && DEEPLAGOON_ENGINE_MEMORY_DIAGNOSTICS
using Content.Server._DeepLagoon.Apartments;
using Content.Server._DeepLagoon.Currency;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.Performance;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Server.Administration.Logs;
using Content.Server.Explosion.EntitySystems;
using Content.Server.GameTicking;
using Content.Server.NPC.Pathfinding;
using Content.Server.Psionics.Glimmer;
using Robust.Server.Diagnostics;

namespace Content.Server._DeepLagoon.Diagnostics;

public sealed partial class MemoryDiagnosticsSystem : EntitySystem
{
    [Dependency] private ServerMemoryDiagnostics _memory = default!;
    [Dependency] private ApartmentSystem _apartments = default!;
    [Dependency] private LagoonCoinSystem _coins = default!;
    [Dependency] private PathfindingSystem _paths = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private CrashRecoverySystem _recovery = default!;
    [Dependency] private StagedMapDeletionSystem _retirement = default!;
    [Dependency] private ExplosionSystem _explosions = default!;
    [Dependency] private SpaceChunkSystem _chunks = default!;
    [Dependency] private PassiveGlimmerReductionSystem _glimmer = default!;
    [Dependency] private IAdminLogManager _adminLogs = default!;

    public override void Initialize()
    {
        base.Initialize();
        _memory.CollectCounters += Collect;
    }

    public override void Shutdown()
    {
        _memory.CollectCounters -= Collect;
        base.Shutdown();
    }

    private void Collect(MemoryDiagnosticCounters counters)
    {
        counters.Add("round.id", _ticker.RoundId);
        _apartments.CollectMemoryDiagnostics(counters.Add);
        _coins.CollectMemoryDiagnostics(counters.Add);
        _paths.CollectMemoryDiagnostics(counters.Add);
        _recovery.CollectMemoryDiagnostics(counters.Add);
        _retirement.CollectMemoryDiagnostics(counters.Add);
        _explosions.CollectMemoryDiagnostics(counters.Add);
        counters.Add("glimmer.history_samples", _glimmer.History.Count);
        counters.Add("space.sleeping_regions", _chunks.SleepingRegions);
        counters.Add("space.pending_deleted_worlds", _chunks.PendingDeletedWorlds);
        counters.Add("space.detached_snapshot_files", _chunks.DetachedSnapshotFiles);
        counters.Add("space.released_regions_total", _chunks.ReleasedRegions);
        counters.Add("space.retiring_roots", _chunks.RetiringRoots);
        counters.Add("space.retiring_entities", _chunks.RetiringEntities);
        if (_adminLogs is AdminLogManager logs)
            logs.CollectMemoryDiagnostics(counters.Add);
    }
}
#endif
