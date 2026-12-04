using Content.Shared.FixedPoint;

namespace Content.Shared.Damage.Prototypes;

public sealed partial class DamageTypePrototype
{
    [DataField, ViewVariables(VVAccess.ReadOnly)]
    public FixedPoint2 WoundHealingMultiplier { get; set; } = 1;
}
