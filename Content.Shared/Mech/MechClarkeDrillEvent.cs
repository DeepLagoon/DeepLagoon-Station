using Content.Shared.Actions;

namespace Content.Shared.Mech;

public sealed partial class MechClarkeDrillEvent : EntityTargetActionEvent
{
    [DataField] public bool Wide;
}
