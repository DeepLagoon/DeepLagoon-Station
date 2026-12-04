using Content.Shared._Shitmed.Body;
using Robust.Shared.GameStates;

namespace Content.Shared.Body.Components;

public sealed partial class BodyComponent
{
    [DataField]
    [Access(Other = AccessPermissions.ReadWrite)]
    public BodyType BodyType = BodyType.Complex;

    [ViewVariables, AutoNetworkedField]
    [Access(Other = AccessPermissions.ReadWrite)]
    public TimeSpan HealAt;
}
