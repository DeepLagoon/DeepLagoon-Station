using System.Numerics;
using Content.Shared.Actions;
using Content.Shared.Movement.Events;
using Robust.Shared.GameStates;
using Robust.Shared.Maths;
using Robust.Shared.Physics;

namespace Content.Shared._DeepLagoon.Mech;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DurandBastionComponent : Component
{
    [DataField] public float EnergyPerSecond = 48f;
    [DataField] public float DeployEnergy = 20f;
    [DataField] public float EnergyPerDamage = 0.5f;
    public const int MaxIntegrity = 2200;

    [AutoNetworkedField] public bool Active;
    [AutoNetworkedField] public float Integrity;

    public bool CollapsePending;

    public EntityUid? ToggleAction;
    public EntityUid? Barrier;
    public EntityUid DeployedParent;
    // Only a Bastion-owned anchor needs to be released when a grid is loaded.
    [DataField] public BodyType? PreAnchorBodyType;
    public Vector2 DeployedPosition;
    public Angle LastFacing;
    public float PaidTimeRemaining;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class DurandBastionBarrierComponent : Component
{
    // Set on the server when the mech deploys this barrier.
    public EntityUid? Chassis;

    // Keep the prototype's twelve arc fixtures in sync with this geometry.
    public const float Radius = 1f;
    public const float HalfAngle = 0.9f;
    public const float Thickness = 0.16f;
    public const int Segments = 12;

    public static Vector2 LocalPoint(float angle, float radius)
        => new(MathF.Sin(angle) * radius, MathF.Cos(angle) * radius);
}

public sealed partial class DurandBastionToggleEvent : InstantActionEvent;

public sealed class SharedDurandBastionSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<DurandBastionComponent, UpdateCanMoveEvent>(OnUpdateCanMove);
    }

    private void OnUpdateCanMove(EntityUid uid, DurandBastionComponent bastion, UpdateCanMoveEvent args)
    {
        if (bastion.Active)
            args.Cancel();
    }
}
