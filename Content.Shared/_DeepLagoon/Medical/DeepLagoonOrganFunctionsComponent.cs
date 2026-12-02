using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DeepLagoonOrganFunctionsComponent : Component
{
    [AutoNetworkedField] public float Eyes = 1f;
    [AutoNetworkedField] public float Brain = 1f;
    [AutoNetworkedField] public float Lungs = 1f;
    [AutoNetworkedField] public bool LiverFailed;
    public bool KidneysFailed;
    public TimeSpan NextLungDamage;
    public TimeSpan NextKidneyDamage;
}
