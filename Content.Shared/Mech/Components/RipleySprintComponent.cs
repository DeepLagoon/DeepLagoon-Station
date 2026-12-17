using Robust.Shared.GameStates;

namespace Content.Shared.Mech.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class RipleySprintComponent : Component
{
    [DataField] public float MovementMultiplier = 1.35f;
    [DataField] public float GrabTimeMultiplier = 0.6f;
    [DataField] public float GrabEnergyMultiplier = 1.25f;
    [DataField] public float EnergyPerSecond = 3f;

    [AutoNetworkedField] public bool Active;

    public EntityUid? ToggleAction;
    public float PaidTimeRemaining;

    public float GetGrabDelay(float normalDelay) => Active ? normalDelay * GrabTimeMultiplier : normalDelay;

    public float GetGrabEnergyDelta(float normalDelta) => Active ? normalDelta * GrabEnergyMultiplier : normalDelta;
}
