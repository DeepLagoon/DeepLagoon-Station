using Content.Shared._DeepLagoon.Construction;
using Content.Shared._Mono.ForceParent;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Popups;
using Content.Shared.Whitelist;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using System.Diagnostics.CodeAnalysis;

namespace Content.Shared._Mono.ShipRepair;

public abstract partial class SharedShipRepairSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private ForceParentSystem _parent = default!;
    [Dependency] private IGameTiming _timing = default!;
    private SharedMapSystem _mapMan => Robust.Shared.IoC.IoCManager.Resolve<Robust.Shared.GameObjects.IEntityManager>().System<SharedMapSystem>();
    [Dependency] private INetManager _net = default!; // .IsServer is kind of a crime but needed to not dupe code
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedChargesSystem _charges = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    private SharedMapSystem _map => Robust.Shared.IoC.IoCManager.Resolve<Robust.Shared.GameObjects.IEntityManager>().System<SharedMapSystem>();
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ConsolePlacementSystem _placement = default!;

    public override void Initialize()
    {
        base.Initialize();

        InitTool();
    }

    /// <summary>
    /// Generate snapshot of grid repair data and store on grid.
    /// </summary>
    public void GenerateRepairData(EntityUid gridUid)
    {
        foreach (var _ in GenerateRepairDataSteps(gridUid)) { }
    }

    /// <summary>
    /// Builds an unpublished blueprint in small batches. The caller must keep the
    /// grid private and paused when advancing across ticks. Disposal leaves the
    /// previous blueprint intact.
    /// </summary>
    public IEnumerable<bool> GenerateRepairDataSteps(EntityUid gridUid)
    {
        if (!TryComp<MapGridComponent>(gridUid, out var grid))
            yield break;

        var stored = EnsureComp<ShipRepairDataComponent>(gridUid);
        if (stored.ShipyardLocked) yield break;
        var previousVersion = stored.SnapshotVersion;
        // Publish only a complete snapshot. An exception must leave the previous blueprint intact.
        var repairData = new ShipRepairDataComponent { ChunkSize = stored.ChunkSize };

        var chunkSize = repairData.ChunkSize;

        // tile snapshot
        var tiles = _map.GetAllTilesEnumerator(gridUid, grid);
        var batch = 0;
        while (tiles.MoveNext(out var mTileRef))
        {
            if (mTileRef == null)
                continue;
            var tileRef = mTileRef.Value;

            var gridIndices = tileRef.GridIndices;
            var chunk = GetCreateChunk(repairData, gridIndices);

            var rel = GetRelativeIndices(gridIndices, chunkSize);
            chunk.Tiles[rel.X + rel.Y * chunkSize] = tileRef.Tile.TypeId;
            if (++batch == 64) { batch = 0; yield return true; }
        }

        // entities snapshot
        // Only direct anchored children are eligible. Walking that hierarchy also
        // avoids a broadphase/shape query over the entire ship.
        var candidates = new List<EntityUid>();
        var children = Transform(gridUid).ChildEnumerator;
        while (children.MoveNext(out var child)) candidates.Add(child);
        foreach (var child in candidates)
        {
            yield return true;
            if (TerminatingOrDeleted(child) || !TryComp<ShipRepairableComponent>(child, out var repairable))
                continue;
            Entity<ShipRepairableComponent> childEnt = (child, repairable);

            var childXform = Transform(childEnt);
            // only ents directly parented to grid and anchored
            if (childXform.ParentUid != gridUid || !childXform.Anchored)
                continue;

            var query = new ShipRepairStoreQueryEvent(true);
            RaiseLocalEvent(childEnt, ref query);
            if (!query.Repairable)
                continue;

            var maybeProtoId = childEnt.Comp.RepairTo;
            if (maybeProtoId == null)
            {
                var meta = MetaData(childEnt);
                if (meta.EntityPrototype == null)
                    continue;
                maybeProtoId = new EntProtoId(meta.EntityPrototype.ID);
            }
            var protoId = maybeProtoId.Value;
            if (Content.Shared._DeepLagoon.Mining.LaserDrillAvailability.IsRetiredPrototype(_proto, protoId)) continue;

            var paletteIndex = repairData.EntityPalette.IndexOf(protoId);
            if (paletteIndex == -1)
            {
                repairData.EntityPalette.Add(protoId);
                paletteIndex = repairData.EntityPalette.Count - 1;
            }

            var localPos = childXform.LocalPosition;
            var gridIndices = _map.LocalToTile(gridUid, grid, childXform.Coordinates);
            var chunk = GetCreateChunk(repairData, gridIndices);

            chunk.Entities[chunk.NextUid++] = new ShipRepairEntitySpecifier
            {
                ProtoIndex = paletteIndex,
                OriginalEntity = GetNetEntity(childEnt),
                Rotation = childXform.LocalRotation,
                LocalPosition = localPos
            };
        }

        if (TerminatingOrDeleted(gridUid) || !TryComp<ShipRepairDataComponent>(gridUid, out var current)
            || current != stored || stored.SnapshotVersion != previousVersion || stored.ShipyardLocked)
            throw new InvalidOperationException("The repair blueprint changed during preparation.");
        stored.Chunks = repairData.Chunks;
        stored.EntityPalette = repairData.EntityPalette;
        stored.SnapshotVersion = Guid.NewGuid();
        Dirty(gridUid, stored);
        var captured = new ShipRepairSnapshotCreatedEvent();
        RaiseLocalEvent(gridUid, ref captured);
    }

    public bool TryRepairTileTile(Entity<ShipRepairDataComponent> grid, Vector2i indices)
    {
        if (!TryGetChunk(grid.Comp, indices, out var chunk) || !TryComp<MapGridComponent>(grid, out var gridComp))
            return false;

        var relative = GetRelativeIndices(indices, grid.Comp.ChunkSize);
        var idx = relative.X + relative.Y * grid.Comp.ChunkSize;

        var tileToPlace = chunk.Tiles[idx];
        if (tileToPlace != Tile.Empty.TypeId)
            _map.SetTile(grid, gridComp, indices, new Tile(tileToPlace));
        return true;
    }

    // Both repair paths may return an original fragment or spawn a replacement.
    // Validate the blueprint position, which can differ from the tool's clicked tile.
    private bool CanPlaceRepair(Entity<MapGridComponent> grid, ShipRepairDataComponent data,
        ShipRepairChunk chunk, ShipRepairEntitySpecifier spec, EntityPrototype prototype)
    {
        var kind = _placement.Kind(prototype);
        if (kind == ConsolePlacementKind.None)
            return true;

        var coords = new EntityCoordinates(grid, spec.LocalPosition);
        if (!_placement.CanPlace(coords, kind))
            return false;

        if (kind != ConsolePlacementKind.Tabletop)
            return true;

        // A legacy blueprint can itself contain a stack. Never offer conflicting
        // tabletop entries together in one paid order, even on an empty deck.
        var tile = _map.TileIndicesFor(grid, coords);
        foreach (var other in chunk.Entities.Values)
        {
            if (other == spec || other.ProtoIndex < 0 || other.ProtoIndex >= data.EntityPalette.Count ||
                _map.TileIndicesFor(grid, new EntityCoordinates(grid, other.LocalPosition)) != tile)
                continue;

            if (_proto.TryIndex(data.EntityPalette[other.ProtoIndex], out var otherProto) &&
                _placement.Kind(otherProto) != ConsolePlacementKind.None)
                return false;
        }
        return true;
    }

    protected Vector2i GetRepairChunkIndices(Vector2i gridIndices, int chunkSize)
    {
        var xCoord = gridIndices.X < 0 ? 1 - chunkSize + gridIndices.X : gridIndices.X;
        var yCoord = gridIndices.Y < 0 ? 1 - chunkSize + gridIndices.Y : gridIndices.Y;
        var x = xCoord / chunkSize;
        var y = yCoord / chunkSize;
        return new Vector2i(x, y);
    }

    protected Vector2i GetRelativeIndices(Vector2i gridIndices, int chunkSize)
    {
        var x = MathHelper.Mod(gridIndices.X, chunkSize);
        var y = MathHelper.Mod(gridIndices.Y, chunkSize);
        return new Vector2i(x, y);
    }

    protected ShipRepairChunk GetCreateChunk(ShipRepairDataComponent data, Vector2i gridIndices)
    {
        var chunkSize = data.ChunkSize;
        var chunkIndices = GetRepairChunkIndices(gridIndices, chunkSize);

        if (!data.Chunks.TryGetValue(chunkIndices, out var chunk))
        {
            chunk = new ShipRepairChunk
            {
                Tiles = new int[chunkSize * chunkSize]
            };
            Array.Fill<int>(chunk.Tiles, Tile.Empty.TypeId);
            data.Chunks[chunkIndices] = chunk;
        }

        return chunk;
    }

    protected bool TryGetChunk(ShipRepairDataComponent data, Vector2i gridIndices, [NotNullWhen(true)] out ShipRepairChunk? chunk)
    {
        var chunkSize = data.ChunkSize;
        var chunkIndices = GetRepairChunkIndices(gridIndices, chunkSize);
        return data.Chunks.TryGetValue(chunkIndices, out chunk);
    }
}
