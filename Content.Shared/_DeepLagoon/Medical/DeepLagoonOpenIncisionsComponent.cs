using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DeepLagoonOpenIncisionsComponent : Component
{
    [AutoNetworkedField]
    public int Count;

    public TimeSpan NextWarning;
}
