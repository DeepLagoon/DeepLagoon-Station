using System.Linq;
using Content.Server._DeepLagoon.Voyages;
using Content.Shared.Parallax.Biomes;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    // Explicit generation/preload work is still allowed to finish. Empty retained
    // surfaces need neither observer streaming nor repeated chunk unload requests:
    // their complete state is persisted by the sector system instead.
    private bool IdleSavedSurface(EntityUid uid) => EntityManager.System<SectorExpeditionSystem>().SuspendPlanetStreaming(uid);

    internal bool CanPersistRuntimeBiome(EntityUid uid)
    {
        if (!TryComp<BiomeComponent>(uid, out var biome)) return true;
        return _loadingChunk?.Request.Biome != biome && _unloadingChunk?.Request.Biome != biome &&
               _markerScan?.Request.Biome != biome && !_markerChunks.ContainsKey(biome) &&
               !_pendingMarkerPreloads.Keys.Any(request => request.Biome == biome) &&
               !_resumingChunks.Any(request => request.Biome == biome);
    }

    /// <summary>Rebuild indexes without rerunning MapInit, templates or loot generation.</summary>
    internal IEnumerable<bool> RestoreRuntimeBiomeTracking(EntityUid uid)
    {
        if (!TryComp<BiomeComponent>(uid, out var biome)) yield break;
        foreach (var entities in biome.LoadedEntities.Values)
            foreach (var (entity, tile) in entities)
            {
                if (!TerminatingOrDeleted(entity)) _generatedEntityTiles[entity] = (biome, tile);
                // Do not infer an "unchanged scenery" baseline from restored objects:
                // an already damaged/mined object must never become fresh scenery.
                yield return true;
            }
    }
}
