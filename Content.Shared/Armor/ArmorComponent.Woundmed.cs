using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared.Body.Part;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Shared.Armor;

public sealed partial class ArmorComponent
{
    [DataField("traumaCoverage")]
    public List<BodyPartType> ArmorCoverage = new();

    [DataField]
    public Dictionary<ProtoId<TraumaTypePrototype>, FixedPoint2>
        TraumaDeductions = new()
        {
            { "Dismemberment", 0 },
            { "BoneDamage", 0 },
            { "OrganDamage", 0 },
            { "VeinsDamage", 0 },
            { "NerveDamage", 0 },
        };
}
