using Robust.Shared.GameStates;

namespace Content.Shared._Shitmed.Medical.Surgery.Tools;

[RegisterComponent, NetworkedComponent]
public sealed partial class SurgeryScrewdriverComponent : Component, ISurgeryToolComponent
{
    public string ToolName => Loc.GetString("dl-cyber-organ-tool-screwdriver");
    [DataField] public bool? Used { get; set; }
    [DataField] public float Speed { get; set; } = 1f;
}
