using System.Numerics;
using Content.Shared.Actions;
using Robust.Shared.GameStates;

namespace Content.Shared.Mech.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class GygaxDashComponent : Component
{
    [DataField] public float EnergyCost = 90f;
    [DataField] public float DashSpeed = 9.5f;
    [DataField] public TimeSpan DashDuration = TimeSpan.FromSeconds(0.65);

    // The client and server movers must agree on the interval in which physics owns the dash.
    [AutoNetworkedField] public TimeSpan DashMotionUntil;
    [DataField] public TimeSpan RecentInputWindow = TimeSpan.FromSeconds(0.35);
    [DataField] public TimeSpan FiringLockTime = TimeSpan.FromSeconds(0.45);

    public EntityUid? Action;
    public Vector2 LastDirection;
    public TimeSpan LastDirectionAt;
    public TimeSpan ReadyAt;
    public TimeSpan FiringLockedUntil;
}

public sealed partial class GygaxDashActionEvent : InstantActionEvent;

/// <summary>Raised on the chassis only after the dash succeeds.</summary>
[ByRefEvent]
public readonly record struct GygaxDashStartedEvent;
