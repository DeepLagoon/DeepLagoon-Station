using System.Numerics;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared.Mech.Components;

/// <summary>Enables body-relative flight and defines the envelope for this chassis.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(fieldDeltas: true)]
public sealed partial class MechSpaceFlightComponent : Component
{
    [DataField, AutoNetworkedField] public bool Active;
    [AutoNetworkedField] public ShuttleButtons HeldButtons;

    [DataField] public float MaxSpeed = 68f;
    [DataField] public float ForwardAcceleration = 28f;
    [DataField] public float ReverseAcceleration = 24f;
    [DataField] public float StrafeAcceleration = 26f;
    [DataField] public float BrakeAcceleration = 45f;
    [DataField] public float MaxAngularSpeed = 3f;
    [DataField] public float AngularAcceleration = 10f;
    [DataField] public float AngularBrakeAcceleration = 16f;
    [DataField] public float EnergyPerSecond = 30f;
    [DataField] public bool LockCamera = true;
    [DataField] public Vector2 CameraZoom = new(1.35f, 1.35f);
    [DataField] public float CameraRotationSpeed = 14f;
    [DataField] public EntProtoId ModeAction = "ActionMechToggleFlight";
    [DataField] public EntProtoId CameraAction = "ActionMechToggleFlightCamera";
    [AutoNetworkedField] public bool CameraUnlocked;

    [DataField] public float SafeImpactSpeed = 6f;
    [DataField] public float CriticalImpactSpeed = 58f;
    [DataField] public float CriticalImpactDamage = 8500f;
    [DataField] public float RadarFireRange = 24f;
    [DataField] public float RadarFireArc = 360f;

    [DataField] public EntityUid? ModeActionEntity;
    [DataField] public EntityUid? CameraActionEntity;
    public float PendingEnergyUse;
    public TimeSpan NextRadarFireAttempt;
}
