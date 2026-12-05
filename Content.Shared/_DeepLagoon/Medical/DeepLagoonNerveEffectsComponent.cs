using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DeepLagoonNerveEffectsComponent : Component
{
    // Only parts with an actual nerve injury. This list is server-side only.
    public readonly HashSet<EntityUid> Parts = new();

    [AutoNetworkedField]
    public float SpeedMultiplier = 1f;

    public TimeSpan NextReflex;
}
