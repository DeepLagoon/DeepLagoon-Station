using Robust.Shared.GameStates;

namespace Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;

[RegisterComponent]
public sealed partial class TraumaBloodlossComponent : Component
{
    /// <summary>
    /// Persistent internal blood loss in percent of maximum blood volume per minute.
    /// </summary>
    [DataField]
    public float Amount = 0.6f;
}
