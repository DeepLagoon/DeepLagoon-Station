using Content.Shared._DeepLagoon.Performance;
using Robust.Shared.Configuration;
using Robust.Shared.Network;

namespace Content.Client._DeepLagoon.Performance;

public sealed class AdaptivePhysicsSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private INetManager _net = default!;
    private bool _controlled;
    private int _velocity, _position;
    private float _sleep;

    public override void Initialize()
    {
        SubscribeNetworkEvent<AdaptivePhysicsSettings>(Apply);
        _net.Disconnect += Disconnected;
    }

    public override void Shutdown()
    {
        _net.Disconnect -= Disconnected;
        Restore();
    }

    private void Apply(AdaptivePhysicsSettings settings)
    {
        if (!settings.Enabled) { Restore(); return; }
        if (settings.VelocityIterations is < 0 or > 128 || settings.PositionIterations is < 0 or > 128 ||
            !float.IsFinite(settings.SleepTime) || settings.SleepTime is < 0 or > 60) return;
        if (!_controlled)
        {
            _velocity = _config.GetCVar(Robust.Shared.CVars.VelocityIterations);
            _position = _config.GetCVar(Robust.Shared.CVars.PositionIterations);
            _sleep = _config.GetCVar(Robust.Shared.CVars.TimeToSleep);
            _controlled = true;
        }
        _config.SetCVar(Robust.Shared.CVars.VelocityIterations, settings.VelocityIterations);
        _config.SetCVar(Robust.Shared.CVars.PositionIterations, settings.PositionIterations);
        _config.SetCVar(Robust.Shared.CVars.TimeToSleep, settings.SleepTime);
    }

    private void Disconnected(object? sender, NetDisconnectedArgs args) => Restore();
    private void Restore()
    {
        if (!_controlled) return;
        _controlled = false;
        _config.SetCVar(Robust.Shared.CVars.VelocityIterations, _velocity);
        _config.SetCVar(Robust.Shared.CVars.PositionIterations, _position);
        _config.SetCVar(Robust.Shared.CVars.TimeToSleep, _sleep);
    }
}
