using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.Botany.Components;

/// <summary>
/// Component for defining what reagents harvested produce will contain for this plant species.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(raiseAfterAutoHandleState: true)]
[Access(typeof(PlantChemicalsSystem), typeof(PlantMutationSystem))]
public sealed partial class PlantChemicalsComponent : Component
{
    /// <summary>
    /// Mapping reagent id -> chemical info for this plant species.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> Chemicals = [];

    [DataField, AutoNetworkedField]
    public bool SynthesisLocked;

    [DataField, AutoNetworkedField]
    public string? SpeciesVariant;

    // Authoritative choices on the species template, not the inherited snapshot.
    [DataField]
    public Dictionary<ProtoId<ReagentPrototype>, PlantChemQuantity> VariantOptions = [];

    [DataField]
    public List<ProtoId<ReagentPrototype>> VariantReplaces = [];
}

[DataDefinition]
[Serializable, NetSerializable]
public partial struct PlantChemQuantity
{
    /// <summary>
    /// Minimum amount of chemical that is added to produce, regardless of the potency
    /// </summary>
    [DataField]
    public FixedPoint2 Min = FixedPoint2.Epsilon;

    /// <summary>
    /// Maximum amount of chemical that can be produced after taking plant potency into account.
    /// </summary>
    [DataField]
    public FixedPoint2 Max;

    /// <summary>
    /// When chemicals are added to produce, the potency of the seed is divided with this value. Final chemical amount is the result plus the `Min` value.
    /// Example: PotencyDivisor of 20 with seed potency of 55 results in 2.75, 55/20 = 2.75. If minimum is 1 then final result will be 3.75 of that chemical, 55/20+1 = 3.75.
    /// </summary>
    [DataField]
    public float PotencyDivisor;

    /// <summary>
    /// Inherent chemical is one that is NOT result of mutation or crossbreeding. These chemicals are removed if species mutation is executed.
    /// </summary>
    [DataField]
    public bool Inherent = true;

    [DataField] public Robust.Shared.Prototypes.EntProtoId? SpeciesOnly;

    /// <summary>Anonymous source contribution curves. No removed chemical identity remains.</summary>
    [DataField] public SynthesisTerm[]? SynthesisTerms;
    [DataField] public float SynthesisReferenceDivisor;

    // Fixed genetic reference; repeated mutations and same-species reproduction
    // cannot ratchet the upper bounds by resetting them on every roll.
    [DataField] public bool MutationBaselineSet;
    [DataField] public FixedPoint2 MutationBaselineMin;
    [DataField] public FixedPoint2 MutationBaselineMax;
    [DataField] public float MutationBaselineDivisor;

    public readonly FixedPoint2 GetAmount(float potency)
    {
        if (SynthesisTerms is { Length: > 0 } terms)
        {
            if (!float.IsFinite(potency) || !float.IsFinite(PotencyDivisor) ||
                !float.IsFinite(SynthesisReferenceDivisor) || PotencyDivisor <= 0 ||
                SynthesisReferenceDivisor <= 0 || Min < FixedPoint2.Zero || Max < Min)
                throw new ArgumentException("Invalid synthesis curve.");
            // Preserve the exact float input when the divisor has not mutated.
            var effectivePotency = PotencyDivisor == SynthesisReferenceDivisor
                ? potency : potency * SynthesisReferenceDivisor / PotencyDivisor;
            if (!float.IsFinite(effectivePotency))
                throw new ArgumentException("Invalid synthesis potency.");
            long cents = Min.Value;
            foreach (var term in terms)
            {
                if (term.Min < FixedPoint2.Zero || term.Max < term.Min ||
                    !float.IsFinite(term.Divisor) || term.Divisor < 0f)
                    throw new ArgumentException("Invalid synthesis term.");
                // Each term uses native FixedPoint2 rounding before summation.
                if (term.Divisor > 0f && effectivePotency > 0f)
                {
                    var extra = effectivePotency / term.Divisor;
                    var scaled = extra * 100f;
                    if (!float.IsFinite(scaled) || (double)scaled > int.MaxValue ||
                        (long)term.Min.Value + FixedPoint2.New(extra).Value > int.MaxValue)
                        throw new ArgumentException("Synthesis term overflow.");
                }
                cents += (long)term.Amount(effectivePotency).Value - term.Min.Value;
            }
            return FixedPoint2.FromCents((int)Math.Clamp(cents, (long)Min.Value, (long)Max.Value));
        }
        var amount = Min;
        if (PotencyDivisor > 0 && potency > 0)
            amount += potency / PotencyDivisor;

        return FixedPoint2.Clamp(amount, Min, Max);
    }
}
