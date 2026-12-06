using Content.Shared.Parallax.Biomes;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    /// <summary>Capture large biome registries by chunk, without copying or mutating the live component.</summary>
    internal IEnumerable<MappingDataNode?> PrepareRuntimeBiome(EntityUid uid, HashSet<EntityUid> graph, EntitySerializer context)
    {
        var source = Comp<BiomeComponent>(uid);
        var header = new BiomeComponent
        {
            Enabled = source.Enabled, Seed = source.Seed, Layers = source.Layers, Template = source.Template,
            MarkerLayers = source.MarkerLayers, ForcedMarkerLayers = source.ForcedMarkerLayers,
        };
        var node = _serialization.WriteValueAs<MappingDataNode>(typeof(BiomeComponent), header, alwaysWrite: true, context: context);
        var modified = new MappingDataNode(); node["modifiedTiles"] = modified;
        var entities = new MappingDataNode(); node["entities"] = entities;
        var chunks = new HashSet<Vector2i>();
        foreach (var chunk in source.ModifiedTiles.Keys) { chunks.Add(chunk); yield return null; }
        foreach (var chunk in source.LoadedEntities.Keys) { chunks.Add(chunk); yield return null; }
        ValueDataNode Key<T>(T value) => (ValueDataNode)_serialization.WriteValue(value, alwaysWrite: true, context: context);
        foreach (var chunk in chunks)
        {
            var edits = source.ModifiedTiles.TryGetValue(chunk, out var existing) ? new HashSet<Vector2i>(existing) : new();
            if (source.LoadedEntities.TryGetValue(chunk, out var loaded))
            {
                var inside = new MappingDataNode();
                foreach (var (entity, tile) in loaded)
                {
                    // Picked-up/deleted scenery is not cargo belonging to this planet.
                    // Remember the vacated tile instead of auto-including the other map
                    // or emitting duplicate "invalid" entity keys.
                    if (graph.Contains(entity)) inside.Add(Key(entity), _serialization.WriteValue(tile, context: context));
                    else edits.Add(tile);
                    yield return null;
                }
                entities.Add(Key(chunk), inside);
            }
            modified.Add(Key(chunk), _serialization.WriteValue(edits, notNullableOverride: true, context: context));
            yield return null;
        }
        var decals = new MappingDataNode(); node["decals"] = decals;
        foreach (var (chunk, values) in source.LoadedDecals)
        { decals.Add(Key(chunk), _serialization.WriteValue(values, notNullableOverride: true, context: context)); yield return null; }
        var loadedChunks = new SequenceDataNode(); node["loadedChunks"] = loadedChunks;
        foreach (var chunk in source.LoadedChunks)
        { loadedChunks.Add(_serialization.WriteValue(chunk, context: context)); yield return null; }
        var pending = new MappingDataNode(); node["pendingMarkers"] = pending;
        foreach (var (chunk, values) in source.PendingMarkers)
        { pending.Add(Key(chunk), _serialization.WriteValue(values, notNullableOverride: true, context: context)); yield return null; }
        var markers = new MappingDataNode(); node["loadedMarkers"] = markers;
        foreach (var (layer, values) in source.LoadedMarkers)
        {
            var origins = new SequenceDataNode();
            foreach (var origin in values) { origins.Add(_serialization.WriteValue(origin, context: context)); yield return null; }
            markers.Add(Key(layer), origins);
        }
        yield return node;
    }
}
