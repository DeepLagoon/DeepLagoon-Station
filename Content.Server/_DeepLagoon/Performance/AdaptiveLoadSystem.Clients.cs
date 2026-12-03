using Content.Shared._DeepLagoon.Performance;
using Robust.Shared.Enums;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class AdaptiveLoadSystem
{
    private AdaptivePhysicsSettings PhysicsSettings() => new(_enabled,
        _config.GetCVar(Robust.Shared.CVars.VelocityIterations), _config.GetCVar(Robust.Shared.CVars.PositionIterations),
        _config.GetCVar(Robust.Shared.CVars.TimeToSleep));

    private void OnAdaptivePlayerStatus(object? sender, SessionStatusEventArgs args)
    {
        if (_enabled && args.NewStatus == SessionStatus.InGame) RaiseNetworkEvent(PhysicsSettings(), args.Session);
    }
}
