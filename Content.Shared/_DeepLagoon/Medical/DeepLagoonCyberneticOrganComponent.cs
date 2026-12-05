using Content.Shared.Body.Organ;
using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

[RegisterComponent, NetworkedComponent]
public sealed partial class DeepLagoonCyberneticOrganComponent : Component
{
    [DataField] public float StructuralDamageMultiplier = 0.65f;
    [DataField] public float FullFunctionIntegrity = 0.6f;
    [DataField] public float OxygenReserve;
    [DataField] public float LifeSupportIntegrity = 0.8f;
    [DataField] public bool IndependentLifeSupport;
    [DataField] public float StaminaRecoveryBonus;
    [DataField] public float GasDamageReduction;
    [DataField] public float AlcoholEffectReduction;

    public static float IntegrityFraction(OrganComponent organ) =>
        organ.IntegrityCap > 0 ? Math.Clamp(organ.OrganIntegrity.Float() / organ.IntegrityCap.Float(), 0f, 1f) : 0f;

    public float Efficiency(OrganComponent organ) =>
        MathF.Min(1f, IntegrityFraction(organ) / Math.Clamp(FullFunctionIntegrity, 0.01f, 1f));
}
