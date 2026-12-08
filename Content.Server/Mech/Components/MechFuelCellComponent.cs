using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server.Mech.Components;

[RegisterComponent]
public sealed partial class MechFuelCellComponent : Component
{
    [DataField]
    public int EmpHits;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    public TimeSpan ResetHitsAt;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    public TimeSpan DisabledUntil;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    public TimeSpan RechargeBlockedUntil;
}
