using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DeepLagoonOrganFunctionsComponent : Component
{
    [AutoNetworkedField] public float Eyes = 1f;
    [AutoNetworkedField] public float Brain = 1f;
    [AutoNetworkedField] public float Lungs = 1f;
    [AutoNetworkedField] public bool LiverFailed;
    [AutoNetworkedField] public float StaminaRecoveryBonus;
    public float OxygenReserve;
    public bool IndependentLifeSupport;
    public bool KidneysFailed;
    public TimeSpan NextLungDamage;
    public TimeSpan NextKidneyDamage;
}
