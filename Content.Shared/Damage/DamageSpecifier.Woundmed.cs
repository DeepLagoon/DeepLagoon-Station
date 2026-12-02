using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Shared.Damage;

public sealed partial class DamageSpecifier
{
    [DataField]
    public Dictionary<ProtoId<DamageTypePrototype>, FixedPoint2>
        WoundSeverityMultipliers { get; set; } = new();
}