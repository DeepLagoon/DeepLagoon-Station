namespace Content.Shared.Body.Components;

[RegisterComponent]
public sealed partial class BrainComponent : Component
{
    [DataField]
    public bool Active = true;
}
