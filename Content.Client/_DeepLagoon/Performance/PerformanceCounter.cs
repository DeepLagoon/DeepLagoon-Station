using Robust.Client.UserInterface.Controls;
using Robust.Shared.Network;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._DeepLagoon.Performance;

public sealed partial class PerformanceCounter : BoxContainer
{
    [Dependency] private IClientNetManager _netManager = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly Label _clientCounter = CreateCounterLabel();
    private readonly Label _serverCounter = CreateCounterLabel();
    private readonly char[] _clientTextBuffer = new char[128];
    private readonly char[] _serverTextBuffer = new char[32];
    private TimeSpan _nextUpdate;

    public PerformanceCounter()
    {
        IoCManager.InjectDependencies(this);
        Orientation = LayoutOrientation.Horizontal;
        SeparationOverride = 0;
        MouseFilter = MouseFilterMode.Ignore;
        AddChild(_clientCounter);
        AddChild(_serverCounter);
    }

    private static Label CreateCounterLabel() => new()
    {
        FontColorShadowOverride = Color.Black,
        ShadowOffsetXOverride = 1,
        ShadowOffsetYOverride = 1,
        MouseFilter = MouseFilterMode.Ignore,
    };

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        if (!VisibleInTree || _timing.RealTime < _nextUpdate)
            return;

        _nextUpdate = _timing.RealTime + TimeSpan.FromSeconds(0.25);
        var fps = _timing.FramesPerSecondAvg;
        var channel = _netManager.ServerChannel;
        var serverTps = _entities.System<ServerFpsSystem>().FramesPerSecond;
        if (channel == null)
            _clientCounter.TextMemory = FormatHelpers.FormatIntoMem(_clientTextBuffer, $"FPS: {fps:N0} | Ping: — | ");
        else
            _clientCounter.TextMemory = FormatHelpers.FormatIntoMem(_clientTextBuffer, $"FPS: {fps:N0} | Ping: {channel.Ping} ms | ");

        if (channel != null && serverTps is { } value)
        {
            _serverCounter.TextMemory = FormatHelpers.FormatIntoMem(_serverTextBuffer, $"Server TPS: {value:N0}");
            _serverCounter.FontColorOverride = value >= 26 ? Color.LimeGreen
                : value >= 20 ? Color.Yellow
                : Color.Red;
        }
        else
        {
            _serverCounter.Text = "Server TPS: —";
            _serverCounter.FontColorOverride = null;
        }
    }
}
