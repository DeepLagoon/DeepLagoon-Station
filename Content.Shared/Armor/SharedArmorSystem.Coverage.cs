using System.Linq;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Explosion;
using Content.Shared.Inventory;

namespace Content.Shared.Armor;

public abstract partial class SharedArmorSystem
{
    private static DamageModifierSet PenetrateSourceArmor(DamageModifierSet modifiers, float penetration)
    {
        if (penetration == 0) return modifiers;
        var result = new DamageModifierSet();
        foreach (var (type, coefficient) in modifiers.Coefficients)
            result.Coefficients[type] = Math.Clamp(coefficient + penetration, 0, 1);
        foreach (var (type, reduction) in modifiers.FlatReduction)
            result.FlatReduction[type] = reduction;
        return result;
    }

    [Dependency] private InventorySystem _coveredInventory = default!;

    // WhiteMoon human_defense.dm averages six bodypart regions when no zone is
    // specified, after multiplying the protection of clothing covering each one.
    private static readonly TargetBodyPart[] CoveredRegions =
    {
        TargetBodyPart.Head, TargetBodyPart.Torso,
        TargetBodyPart.LeftArm, TargetBodyPart.RightArm,
        TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg,
    };

    private static readonly TargetBodyPart[] TargetableRegions =
    {
        TargetBodyPart.Head, TargetBodyPart.Torso, TargetBodyPart.Groin,
        TargetBodyPart.LeftArm, TargetBodyPart.LeftHand, TargetBodyPart.RightArm, TargetBodyPart.RightHand,
        TargetBodyPart.LeftLeg, TargetBodyPart.LeftFoot, TargetBodyPart.RightLeg, TargetBodyPart.RightFoot,
    };

    private DamageModifierSet GetCoveredModifiers(EntityUid item, TargetBodyPart? target, out float explosion)
    {
        var pieces = GetCoveredArmor(Transform(item).ParentUid);
        var regions = target is {} part && part != TargetBodyPart.All
            ? TargetableRegions.Where(region => (region & part) != 0).ToArray()
            : CoveredRegions;
        var modifiers = new DamageModifierSet();
        explosion = 1;
        if (regions.Length == 0 || pieces.Count == 0) return modifiers;
        foreach (var type in pieces.SelectMany(p => p.Modifiers.Coefficients.Keys).Distinct())
        {
            var sum = 0f;
            foreach (var region in regions)
            {
                var coefficient = 1f;
                foreach (var piece in pieces)
                    if ((piece.Coverage!.Value & region) != 0) coefficient *= piece.Modifiers.Coefficients.GetValueOrDefault(type, 1);
                sum += coefficient;
            }
            modifiers.Coefficients[type] = sum / regions.Length;
        }
        explosion = 0;
        foreach (var region in regions)
            explosion += GetBlastCoefficient(pieces, region) / regions.Length;
        return modifiers;
    }

    private List<ArmorComponent> GetCoveredArmor(EntityUid wearer)
    {
        var pieces = new List<ArmorComponent>();
        var equipment = _coveredInventory.GetSlotEnumerator(wearer, SlotFlags.WITHOUT_POCKET);
        while (equipment.NextItem(out var uid))
            if (TryComp<ArmorComponent>(uid, out var armor) && armor.Coverage != null)
                pieces.Add(armor);
        return pieces;
    }

    private static float GetBlastCoefficient(List<ArmorComponent> pieces, TargetBodyPart region)
    {
        var coefficient = 1f;
        foreach (var piece in pieces)
            if ((piece.Coverage!.Value & region) != 0)
                coefficient *= piece.CoveredExplosionCoefficient;
        return coefficient;
    }

    /// <summary>Replaces the already-applied average clothing resistance with the local one.</summary>
    public Dictionary<TargetBodyPart, float>? GetAnatomicalBlastScales(EntityUid wearer)
    {
        var pieces = GetCoveredArmor(wearer);
        if (pieces.Count == 0)
            return null;

        var average = 0f;
        foreach (var region in CoveredRegions)
            average += GetBlastCoefficient(pieces, region) / CoveredRegions.Length;
        if (average <= 0f)
            return null;

        var scales = new Dictionary<TargetBodyPart, float>(TargetableRegions.Length);
        foreach (var region in TargetableRegions)
            scales.Add(region, GetBlastCoefficient(pieces, region) / average);
        return scales;
    }

    private TargetBodyPart GetArmorSlotCoverage(EntityUid item)
    {
        var equipment = _coveredInventory.GetSlotEnumerator(Transform(item).ParentUid, SlotFlags.WITHOUT_POCKET);
        while (equipment.NextItem(out var equipped, out var slot))
        {
            if (equipped != item)
                continue;

            var flags = slot.SlotFlags;
            var coverage = (TargetBodyPart) 0;
            if ((flags & (SlotFlags.HEAD | SlotFlags.HELMETCOVER | SlotFlags.HELMETATTACHMENT | SlotFlags.MASK | SlotFlags.BALACLAVA)) != 0)
                coverage |= TargetBodyPart.Head;
            if ((flags & (SlotFlags.OUTERCLOTHING | SlotFlags.INNERCLOTHING | SlotFlags.BELT | SlotFlags.BACK)) != 0)
                coverage |= TargetBodyPart.Torso | TargetBodyPart.Groin;
            if ((flags & SlotFlags.GLOVES) != 0)
                coverage |= TargetBodyPart.Hands;
            if ((flags & SlotFlags.LEGS) != 0)
                coverage |= TargetBodyPart.Legs;
            if ((flags & SlotFlags.FEET) != 0)
                coverage |= TargetBodyPart.Feet;
            return coverage;
        }

        return 0;
    }

    private void OnCoveredExplosionResistance(Entity<ArmorComponent> ent, ref InventoryRelayedEvent<GetExplosionResistanceEvent> args)
    {
        if (ent.Comp.Coverage == null || args.Args.CoveredArmorApplied) return;
        args.Args.CoveredArmorApplied = true;
        GetCoveredModifiers(ent, null, out var explosion);
        args.Args.DamageCoefficient *= explosion;
    }
}
