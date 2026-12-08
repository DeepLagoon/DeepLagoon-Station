namespace Content.Server._Mono.Radar;

/// <summary>
/// Replaces this entity's radar signature with an anonymous interference area.
/// </summary>
[RegisterComponent]
public sealed partial class RadarInterferenceComponent : Component
{
    /// <summary>Width and height of the reported map cell, in metres.</summary>
    [DataField]
    public float AreaSize = 51.2f;

    /// <summary>Assigned once on startup, then retained in saved component data.</summary>
    [DataField]
    public Color? Color;

    /// <summary>Opacity of the interference, from zero to one.</summary>
    [DataField]
    public float Intensity = 0.8f;
}
