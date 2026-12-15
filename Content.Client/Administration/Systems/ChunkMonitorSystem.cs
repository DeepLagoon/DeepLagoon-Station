using Content.Shared.Administration;

namespace Content.Client.Administration.Systems;

public sealed class ChunkMonitorSystem : EntitySystem
{
    public event Action<ChunkMonitorStateMessage>? OnState;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<ChunkMonitorStateMessage>(OnStateReceived);
    }

    private void OnStateReceived(ChunkMonitorStateMessage msg, EntitySessionEventArgs args)
    {
        OnState?.Invoke(msg);
    }

    public void RequestState()
    {
        RaiseNetworkEvent(new RequestChunkMonitorStateMessage());
    }

    public void SetSettings(int player, int ghost, float lookahead, int biome)
    {
        RaiseNetworkEvent(new SetChunkMonitorSettingsMessage(player, ghost, lookahead, biome));
    }
}
