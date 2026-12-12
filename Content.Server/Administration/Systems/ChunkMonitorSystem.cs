using System.Collections.Generic;
using System.Linq;
using Content.Server.Administration.Managers;
using Content.Server.Worldgen.Components;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Player;

namespace Content.Server.Administration.Systems;

public sealed class ChunkMonitorSystem : EntitySystem
{
    [Dependency] private readonly IAdminManager _admins = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<RequestChunkMonitorStateMessage>(OnRequest);
        SubscribeNetworkEvent<SetChunkMonitorSettingsMessage>(OnSetSettings);
    }

    private void OnRequest(RequestChunkMonitorStateMessage msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession is not { } session)
            return;

        if (!_admins.IsAdmin(session))
            return;

        RaiseNetworkEvent(BuildState(), session.Channel);
    }

    private void OnSetSettings(SetChunkMonitorSettingsMessage msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession is not { } session)
            return;

        if (!_admins.IsAdmin(session))
            return;

        var player = Math.Clamp(msg.PlayerLoadRadius, 1, 32);
        var ghost = Math.Clamp(msg.GhostLoadRadius, 0, 32);
        var lookahead = Math.Clamp(msg.VelocityLookaheadSeconds, 0f, 10f);
        var biome = Math.Clamp(msg.BiomeLoadRadiusChunks, 0, 64);

        _cfg.SetCVar(CCVars.WorldgenPlayerLoadRadius, player);
        _cfg.SetCVar(CCVars.WorldgenGhostLoadRadius, ghost);
        _cfg.SetCVar(CCVars.WorldgenVelocityLookaheadSeconds, lookahead);
        _cfg.SetCVar(CCVars.BiomeLoadRadiusChunks, biome);

        RaiseNetworkEvent(BuildState(), session.Channel);
    }

    private ChunkMonitorStateMessage BuildState()
    {
        var maps = new List<ChunkMonitorMapInfo>();
        var mapQuery = EntityQueryEnumerator<MapComponent, MetaDataComponent>();
        while (mapQuery.MoveNext(out var uid, out var map, out var meta))
        {
            var chunks = new List<Vector2i>();
            var chunkQuery = EntityQueryEnumerator<WorldChunkComponent, LoadedChunkComponent>();
            while (chunkQuery.MoveNext(out _, out var chunk, out _))
            {
                if (chunk.Map == uid)
                    chunks.Add(chunk.Coordinates);
            }

            chunks.Sort((a, b) => a.Y == b.Y ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            maps.Add(new ChunkMonitorMapInfo((int) map.MapId, meta.EntityName ?? $"Map {map.MapId}", chunks));
        }

        maps.Sort((a, b) => a.MapId.CompareTo(b.MapId));
        return new ChunkMonitorStateMessage(
            maps,
            _cfg.GetCVar(CCVars.WorldgenPlayerLoadRadius),
            _cfg.GetCVar(CCVars.WorldgenGhostLoadRadius),
            _cfg.GetCVar(CCVars.WorldgenVelocityLookaheadSeconds),
            _cfg.GetCVar(CCVars.BiomeLoadRadiusChunks));
    }
}
