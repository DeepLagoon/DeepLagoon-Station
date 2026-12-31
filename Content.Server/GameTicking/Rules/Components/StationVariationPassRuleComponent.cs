namespace Content.Server.GameTicking.Rules.Components;

/// <summary>
/// A single pass of station variation.
/// </summary>
[RegisterComponent]
public sealed partial class StationVariationPassRuleComponent : Component
{
    /// <summary>Skip initial decoration when a station is recreated for an existing grid.</summary>
    [DataField]
    public bool SkipOnRestore;
}
