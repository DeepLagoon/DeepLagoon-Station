using System;
using System.Collections.Generic;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;

namespace Content.Shared.Administration;

[Serializable, NetSerializable]
public sealed class RequestChunkMonitorStateMessage : EntityEventArgs
{
}

[Serializable, NetSerializable]
public sealed class ChunkMonitorStateMessage : EntityEventArgs
{
    public List<ChunkMonitorMapInfo> Maps = new();
    public int PlayerLoadRadius;
    public int GhostLoadRadius;
    public float VelocityLookaheadSeconds;
    public int BiomeLoadRadiusChunks;

    public ChunkMonitorStateMessage()
    {
    }

    public ChunkMonitorStateMessage(List<ChunkMonitorMapInfo> maps, int playerLoadRadius, int ghostLoadRadius, float velocityLookaheadSeconds, int biomeLoadRadiusChunks)
    {
        Maps = maps;
        PlayerLoadRadius = playerLoadRadius;
        GhostLoadRadius = ghostLoadRadius;
        VelocityLookaheadSeconds = velocityLookaheadSeconds;
        BiomeLoadRadiusChunks = biomeLoadRadiusChunks;
    }
}

[Serializable, NetSerializable]
public sealed record ChunkMonitorMapInfo(int MapId, string Name, List<Vector2i> LoadedChunks)
{
    public ChunkMonitorMapInfo() : this(0, string.Empty, new List<Vector2i>())
    {
    }
}

[Serializable, NetSerializable]
public sealed class SetChunkMonitorSettingsMessage : EntityEventArgs
{
    public int PlayerLoadRadius;
    public int GhostLoadRadius;
    public float VelocityLookaheadSeconds;
    public int BiomeLoadRadiusChunks;

    public SetChunkMonitorSettingsMessage()
    {
    }

    public SetChunkMonitorSettingsMessage(int playerLoadRadius, int ghostLoadRadius, float velocityLookaheadSeconds, int biomeLoadRadiusChunks)
    {
        PlayerLoadRadius = playerLoadRadius;
        GhostLoadRadius = ghostLoadRadius;
        VelocityLookaheadSeconds = velocityLookaheadSeconds;
        BiomeLoadRadiusChunks = biomeLoadRadiusChunks;
    }
}
