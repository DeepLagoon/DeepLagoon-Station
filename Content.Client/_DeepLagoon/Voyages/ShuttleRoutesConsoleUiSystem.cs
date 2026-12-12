using Content.Shared._DeepLagoon.Voyages;
using Content.Shared.GameTicking;
using Robust.Shared.Timing;

namespace Content.Client._DeepLagoon.Voyages;

/// <summary>Client-side system for handling the shuttle console routes tab.</summary>
public sealed class ShuttleRoutesConsoleUiSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;

    public ShuttleRouteMapScreen? RoutesScreen { get; private set; }
    private TimeSpan _next;

    public override void Initialize()
    {
        SubscribeNetworkEvent<ShuttleRouteMapSnapshot>(OnRoutesSnapshot);
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(_ => Close());
    }

    public void Open(EntityUid console)
    {
        if (RoutesScreen?.Console != GetNetEntity(console)) Close();
        if (RoutesScreen == null)
        {
            RoutesScreen = new ShuttleRouteMapScreen();
            RoutesScreen.RequestRefresh += () => RaiseNetworkEvent(new ShuttleRouteMapRequest());
        }
        if (RoutesScreen.IsOpen) RoutesScreen.MoveToFront(); else RoutesScreen.OpenCentered();
        _next = TimeSpan.Zero;
    }

    public void Close()
    {
        RoutesScreen?.Close();
        RoutesScreen?.Dispose();
        RoutesScreen = null;
    }

    public override void FrameUpdate(float frameTime)
    {
        if (RoutesScreen is not { IsOpen: true } || _timing.RealTime < _next) return;
        _next = _timing.RealTime + TimeSpan.FromSeconds(2);
        RaiseNetworkEvent(new ShuttleRouteMapRequest());
    }

    private void OnRoutesSnapshot(ShuttleRouteMapSnapshot snapshot, EntitySessionEventArgs args)
    {
        RoutesScreen?.UpdateState(snapshot);
    }

    public override void Shutdown()
    {
        Close();
        base.Shutdown();
    }
}