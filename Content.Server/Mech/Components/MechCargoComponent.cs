namespace Content.Server.Mech.Components;

[RegisterComponent]
public sealed partial class MechCargoComponent : Component
{
    [DataField]
    public float Range = 3.75f;

    [DataField]
    public int Capacity = 10;

    [DataField]
    public bool MagnetEnabled = true;

    [DataField]
    public EntityUid? ToggleAction;

    [DataField]
    public EntityUid? OpenAction;
}
