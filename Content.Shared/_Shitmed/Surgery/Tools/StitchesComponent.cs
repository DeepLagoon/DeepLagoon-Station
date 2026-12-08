using Robust.Shared.GameStates;

namespace Content.Shared._Shitmed.Medical.Surgery.Tools;

/// <summary>
/// Allows a tool to perform surgical suturing steps.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class StitchesComponent : Component, ISurgeryToolComponent
{
    public string ToolName => Loc.GetString("dl-surgery-tool-stitches");

    [DataField]
    public bool? Used { get; set; }

    [DataField]
    public float Speed { get; set; } = 1f;
}
