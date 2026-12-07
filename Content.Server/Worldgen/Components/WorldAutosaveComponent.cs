namespace Content.Server.Worldgen.Components;

/// <summary>
///     Marks a map/grid entity for periodic world autosave.
/// </summary>
[RegisterComponent]
public sealed partial class WorldAutosaveComponent : Component
{
    /// <summary>
    ///     Save path relative to UserData. If empty, autosave path is generated.
    /// </summary>
    [DataField("path")]
    public string? Path;

    [DataField("enabled")]
    public bool Enabled = true;

    [ViewVariables]
    public TimeSpan NextSave;
}
