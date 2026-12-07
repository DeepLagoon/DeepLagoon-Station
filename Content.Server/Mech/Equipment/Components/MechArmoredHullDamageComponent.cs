using Content.Shared.FixedPoint;

namespace Content.Server.Mech.Equipment.Components;

/// <summary>Extra structural damage against non-penetrable hull armor mounted on a grid.</summary>
[RegisterComponent]
public sealed partial class MechArmoredHullDamageComponent : Component
{
    [DataField(required: true)]
    public FixedPoint2 StructuralBonus;
}
