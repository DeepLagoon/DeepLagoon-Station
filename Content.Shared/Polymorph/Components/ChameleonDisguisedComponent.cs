using Content.Shared.Polymorph.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Physics;

namespace Content.Shared.Polymorph.Components;

/// <summary>
/// Added to a player when they use a chameleon projector.
/// Handles making them invisible and revealing when damaged enough or switching hands.
/// </summary>
[RegisterComponent, NetworkedComponent, Access(typeof(SharedChameleonProjectorSystem))]
[AutoGenerateComponentState]
public sealed partial class ChameleonDisguisedComponent : Component
{
    [DataField]
    public BodyType? BodyTypeBeforeAnchor;

    [DataField]
    public bool DisguiseRotationLocked;
    /// <summary>
    /// The disguise entity parented to the player.
    /// </summary>
    [DataField, AutoNetworkedField]
    public EntityUid Disguise;

    /// <summary>
    /// For client, whether the user's sprite was previously visible or not.
    /// </summary>
    [DataField]
    public bool WasVisible;
}
