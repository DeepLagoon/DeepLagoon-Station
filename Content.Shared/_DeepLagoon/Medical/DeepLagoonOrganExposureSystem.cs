using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.CCVar;
using Robust.Shared.Configuration;
using System.Linq;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Systems;
using Content.Shared.Eye.Blinding.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Rejuvenate;
using Robust.Shared.Timing;
using Robust.Shared.Random;
using Robust.Shared.Network;

namespace Content.Shared._DeepLagoon.Medical;

/// <summary>
/// Cumulative organ injuries from actual damage and exposure, separate from body HP.
/// No update loop or fake wounds. One bounded modifier per organ, repaired by surgery.
/// </summary>
public sealed class DeepLagoonOrganExposureSystem : EntitySystem
{
    public const string ExposureModifier = "DeepLagoonOrganExposure";
    [Dependency] private IConfigurationManager _deepLagoonSurgeryConfig = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private TraumaSystem _trauma = default!;
    [Dependency] private DeepLagoonNerveEffectsSystem _organic = default!;
    [Dependency] private MobStateSystem _mob = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private BlindableSystem _blind = default!;
    [Dependency] private BlurryVisionSystem _blur = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DeepLagoonOrganicPhysiologyComponent, DamageChangedEvent>(OnDamageChanged);
        SubscribeLocalEvent<DeepLagoonOrganicPhysiologyComponent, DeepLagoonExplosionDamageAppliedEvent>(OnExplosionDamageApplied);
        // Vital organs must be restored before the vanilla healing handler tries to revive.
        SubscribeLocalEvent<DeepLagoonOrganicPhysiologyComponent, RejuvenateEvent>(OnRejuvenate,
            before: [typeof(DamageableSystem)]);
        SubscribeLocalEvent<DeepLagoonOrganFunctionsComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
        SubscribeLocalEvent<DeepLagoonOrganFunctionsComponent, GetBlurEvent>(OnGetBlur);
    }

    private void OnDamageChanged(EntityUid uid, DeepLagoonOrganicPhysiologyComponent comp, DamageChangedEvent args)
    {
        if (_net.IsClient || !args.DamageIncreased || args.DamageDelta is not { } delta
            || _mob.IsDead(uid))
            return;

        // Body damage that has actually passed resistances, not the mere presence of a drug.
        if (delta.DamageDict.TryGetValue("Poison", out var poison) && poison > 0)
            DamageSlot(uid, "kidneys", MathF.Min(1f, poison.Float() * 0.05f));
        if (delta.DamageDict.TryGetValue("Radiation", out var radiation) && radiation > 0)
            DamageSlot(uid, "liver", MathF.Min(0.35f, radiation.Float() * 0.01f));
    }

    // The existing post-damage event runs only after normal wound processing.
    // Blast pressure can injure several surviving organs without spawning fake wounds.
    private void OnExplosionDamageApplied(Entity<DeepLagoonOrganicPhysiologyComponent> ent,
        ref DeepLagoonExplosionDamageAppliedEvent args)
    {
        if (!_deepLagoonSurgeryConfig.GetCVar(SurgeryCVars.DeepLagoonSurgeryEnabled))
            return;

        var body = ent.Owner;
        if (!_net.IsServer || args.IsProjectile || TerminatingOrDeleted(body)
            || EntityManager.IsQueuedForDeletion(body) || _mob.IsDead(body)
            || HasComp<GodmodeComponent>(body))
            return;

        foreach (var (part, _) in _body.GetBodyChildren(body))
        {
            if (!_organic.IsOrganicPart(part) || HasComp<GodmodeComponent>(part))
                continue;

            var damage = args.Damage.GetTotal().Float();
            if (args.PartDamage is { } affected)
            {
                if (!affected.TryGetValue(part, out var local))
                    continue;
                // The untargeted splash applies half damage to each individual part.
                damage = local.GetTotal().Float() * 2f;
            }
            if (damage < 4f)
                continue;
            var chance = Math.Clamp(0.55f + damage * 0.0125f, 0f, 0.98f);

            foreach (var (id, organ) in _body.GetPartOrgans(part))
            {
                if (TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body))
                    return;
                if (organ.Body != body || !_organic.CanTakeOrganTrauma(id) || organ.IntegrityCap <= 0 || organ.OrganIntegrity <= 0
                    || TerminatingOrDeleted(id) || EntityManager.IsQueuedForDeletion(id)
                    || HasComp<GodmodeComponent>(id) || !_random.Prob(chance))
                    continue;

                // Cap the extra blast injury at 25% of full organ integrity per event.
                var amount = MathF.Min(damage * 0.30f, organ.IntegrityCap.Float() * 0.25f);
                if (organ.SlotId is ("eye" or "eyes"))
                    amount *= 0.8f;
                if (!_organic.IsOrganicOrgan(id))
                    amount *= GetStructuralDamageMultiplier(id);
                else if (HasComp<DeepLagoonReinforcedOrgansComponent>(body))
                    amount *= 0.85f;
                ApplyOrganDamage(id, organ, amount);
            }
        }
    }

    private bool ApplyOrganDamage(EntityUid id, OrganComponent organ, float amount)
    {
        if (!_deepLagoonSurgeryConfig.GetCVar(SurgeryCVars.DeepLagoonSurgeryEnabled)
            || !_organic.CanTakeOrganTrauma(id))
            return false;
        var change = FixedPoint2.Min(FixedPoint2.New(MathF.Max(0.01f, amount)), organ.OrganIntegrity);
        if (change <= 0)
            return false;
        organ.IntegrityModifiers.TryGetValue((ExposureModifier, id), out var oldDamage);
        return _trauma.TrySetOrganDamageModifier(id,
            FixedPoint2.Min(oldDamage + change, organ.IntegrityCap), id, ExposureModifier, organ);
    }

    public bool DamageSlot(EntityUid body, string slot, float amount)
    {
        if (!_deepLagoonSurgeryConfig.GetCVar(SurgeryCVars.DeepLagoonSurgeryEnabled)
            || _net.IsClient || amount <= 0 || !float.IsFinite(amount)
            || TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body)
            || !HasComp<DeepLagoonOrganicPhysiologyComponent>(body) || _mob.IsDead(body)
            || HasComp<GodmodeComponent>(body))
            return false;

        foreach (var (part, _) in _body.GetBodyChildren(body))
        {
            if (!_organic.IsOrganicPart(part))
                continue;
            foreach (var (id, organ) in _body.GetPartOrgans(part))
            {
                if (organ.Body != body || (organ.SlotId != slot && !(slot == "brain" && organ.SlotId == "core"))
                    || organ.OrganIntegrity <= 0 || !_organic.IsOrganicOrgan(id)
                    || TerminatingOrDeleted(id) || EntityManager.IsQueuedForDeletion(id))
                    continue;

                // FixedPoint2 has hundredth precision; tiny exposures accumulate without a new trauma entity.
                return ApplyOrganDamage(id, organ, amount);
            }
        }
        return false;
    }

    public float GetStructuralDamageMultiplier(EntityUid organ) =>
        TryComp<DeepLagoonCyberneticOrganComponent>(organ, out var cybernetic)
            ? Math.Clamp(cybernetic.StructuralDamageMultiplier, 0.01f, 1f)
            : 0.65f;

    private void OnRejuvenate(EntityUid uid, DeepLagoonOrganicPhysiologyComponent component, RejuvenateEvent args)
    {
        if (!_net.IsServer)
            return;
        _trauma.DeepLagoonRejuvenateBody(uid);
        foreach (var (part, _) in _body.GetBodyChildren(uid))
        {
            RemComp<DeepLagoonJawFractureComponent>(part);
            RemComp<DeepLagoonHearingTraumaComponent>(part);
        }
        RemComp<DeepLagoonJawFractureComponent>(uid);
        RemComp<DeepLagoonHearingTraumaComponent>(uid);
        RefreshFunctions(uid);
    }

    private void OnRefreshSpeed(EntityUid uid, DeepLagoonOrganFunctionsComponent component, RefreshMovementSpeedModifiersEvent args)
    {
        if (component.LiverFailed)
            args.ModifySpeed(0.95f, 0.95f);
    }

    private void OnGetBlur(EntityUid uid, DeepLagoonOrganFunctionsComponent component, GetBlurEvent args)
    {
        // Preserve normal eye damage / glasses. Structural damage contributes a blur floor.
        args.Blur = MathF.Max(args.Blur, 3f * (1f - component.Eyes));
    }

    public void RefreshFunctions(EntityUid body)
    {
        if (!_net.IsServer || TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body)
            || !HasComp<DeepLagoonOrganicPhysiologyComponent>(body))
            return;

        float eyes = 1f, brain = 1f, lungs = 1f, liver = 1f, kidneys = 1f;
        var oxygenReserve = 0f;
        var staminaRecoveryBonus = 0f;
        var independentLifeSupport = false;
        var destroyedCyberneticHeart = false;
        var minorDamage = false;
        foreach (var (part, _) in _body.GetBodyChildren(body))
        {
            if (!_organic.IsOrganicPart(part))
                continue;
            foreach (var (id, organ) in _body.GetPartOrgans(part))
            {
                if (organ.Body != body || !_organic.CanTakeOrganTrauma(id) || organ.IntegrityCap <= 0 || TerminatingOrDeleted(id)
                    || EntityManager.IsQueuedForDeletion(id))
                    continue;
                var fraction = Math.Clamp(organ.OrganIntegrity.Float() / organ.IntegrityCap.Float(), 0f, 1f);
                if (_organic.IsOrganicOrgan(id))
                    minorDamage |= fraction >= 0.9f && fraction < 1f;
                else if (TryComp<DeepLagoonCyberneticOrganComponent>(id, out var cybernetic))
                {
                    var integrity = fraction;
                    fraction = organ.Enabled ? cybernetic.Efficiency(organ) : 0f;
                    if (organ.SlotId == "lungs")
                    {
                        oxygenReserve = MathF.Max(oxygenReserve, cybernetic.OxygenReserve * fraction);
                        independentLifeSupport |= organ.Enabled && integrity > 0f && cybernetic.IndependentLifeSupport
                            && integrity >= cybernetic.LifeSupportIntegrity;
                    }
                    if (organ.SlotId == "heart")
                    {
                        staminaRecoveryBonus = MathF.Max(staminaRecoveryBonus, cybernetic.StaminaRecoveryBonus * fraction);
                        destroyedCyberneticHeart |= integrity <= 0f;
                    }
                }
                else
                {
                    // Full function until a lower integrity threshold; zero still gives the same failure effect.
                    // Eye effects start below 50%, brain below 42%, lungs below 30% (severe below 18%).
                    var threshold = organ.SlotId is ("eye" or "eyes") ? 0.5f : 0.6f;
                    fraction = MathF.Min(1f, fraction / threshold);
                }
                switch (organ.SlotId)
                {
                    case "eye":
                    case "eyes": eyes = MathF.Min(eyes, fraction); break;
                    case "core":
                    case "brain": brain = MathF.Min(brain, fraction); break;
                    case "lung":
                    case "lungs": lungs = MathF.Min(lungs, fraction); break;
                    case "liver": liver = MathF.Min(liver, fraction); break;
                    case "kidney":
                    case "kidneys": kidneys = MathF.Min(kidneys, fraction); break;
                }
            }
        }

        if (TryComp<DeepLagoonOrganicPhysiologyComponent>(body, out var physiology))
            physiology.HasMinorOrganDamage = minorDamage;

        var affected = eyes < 1f || brain < 0.7f || lungs < 0.5f || liver <= 0f || kidneys <= 0f
            || oxygenReserve > 0f || independentLifeSupport || staminaRecoveryBonus > 0f;
        if (!affected && !destroyedCyberneticHeart && !HasComp<DeepLagoonOrganFunctionsComponent>(body))
            return;

        var functions = EnsureComp<DeepLagoonOrganFunctionsComponent>(body);
        var eyeChanged = functions.Eyes != eyes;
        var liverChanged = functions.LiverFailed != (liver <= 0f);
        var networkChanged = eyeChanged || liverChanged || functions.Brain != brain || functions.Lungs != lungs
            || functions.StaminaRecoveryBonus != staminaRecoveryBonus;
        if (LungInterval(functions.Lungs) != LungInterval(lungs))
            functions.NextLungDamage = TimeSpan.Zero;
        if (functions.KidneysFailed != (kidneys <= 0f))
            functions.NextKidneyDamage = TimeSpan.Zero;
        functions.Eyes = eyes;
        functions.Brain = brain;
        functions.Lungs = lungs;
        functions.LiverFailed = liver <= 0f;
        functions.KidneysFailed = kidneys <= 0f;
        functions.OxygenReserve = oxygenReserve;
        functions.IndependentLifeSupport = independentLifeSupport;
        functions.StaminaRecoveryBonus = staminaRecoveryBonus;
        if (networkChanged)
            Dirty(body, functions);
        if (eyeChanged)
        {
            _blind.UpdateIsBlind(body);
            _blur.UpdateBlurMagnitude(body);
        }
        if (liverChanged)
            _movement.RefreshMovementSpeedModifiers(body);
        if (!affected)
            RemComp<DeepLagoonOrganFunctionsComponent>(body);

        // Inserting an already destroyed heart does not raise an integrity-change event.
        if (destroyedCyberneticHeart && !_mob.IsDead(body))
            _mob.ChangeMobState(body, Content.Shared.Mobs.MobState.Dead);
    }

    /// <summary>Runs only on the existing respiration interval; healthy bodies do not enumerate organs.</summary>
    public void ProcessOrganMaintenance(EntityUid body, bool dead)
    {
        if (!_net.IsServer || !TryComp<DeepLagoonOrganicPhysiologyComponent>(body, out var physiology)
            || HasComp<GodmodeComponent>(body))
            return;

        var now = _timing.CurTime;
        if (physiology.WasDead != dead)
        {
            physiology.WasDead = dead;
            physiology.NextOrganMaintenance = now + TimeSpan.FromSeconds(30);
            return;
        }
        if (!dead && !physiology.HasMinorOrganDamage)
        {
            physiology.NextOrganMaintenance = TimeSpan.Zero;
            return;
        }
        if (!Due(now, ref physiology.NextOrganMaintenance, 30))
            return;

        // Follow existing decay rules, including cold storage.
        if (dead && !EntityManager.System<SharedRottingSystem>().IsRotProgressing(body, null))
            return;

        foreach (var (part, _) in _body.GetBodyChildren(body).ToArray())
        {
            if (!_organic.IsOrganicPart(part))
                continue;
            foreach (var (id, organ) in _body.GetPartOrgans(part).ToArray())
            {
                if (organ.Body != body || !_organic.IsOrganicOrgan(id) || organ.IntegrityCap <= 0 || TerminatingOrDeleted(id)
                    || EntityManager.IsQueuedForDeletion(id) || HasComp<GodmodeComponent>(id))
                    continue;
                if (dead)
                {
                    if (organ.OrganIntegrity > 0 && organ.SlotId is ("heart" or "brain" or "core"))
                        ApplyOrganDamage(id, organ, organ.IntegrityCap.Float() * 0.006f);
                }
                else
                    _trauma.HealMinorOrganDamage(id, organ);
            }
        }
    }

    public bool HasLungFailure(EntityUid body) =>
        TryComp<DeepLagoonOrganFunctionsComponent>(body, out var functions) && functions.Lungs <= 0f;

    public bool HasDamagedLungs(EntityUid body) =>
        TryComp<DeepLagoonOrganFunctionsComponent>(body, out var functions) && functions.Lungs < 0.5f;

    private static int LungInterval(float fraction) => fraction <= 0f || fraction >= 0.5f ? 0 : fraction < 0.3f ? 4 : 5;

    /// <summary>Called by the existing respiration interval, not an additional global Update.</summary>
    public void ProcessSymptoms(EntityUid body, bool alreadySuffocating)
    {
        if (!_net.IsServer || !TryComp<DeepLagoonOrganFunctionsComponent>(body, out var functions)
            || _mob.IsDead(body))
            return;
        var now = _timing.CurTime;
        if (functions.KidneysFailed && Due(now, ref functions.NextKidneyDamage, 2))
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Poison"] = 0.5f;
            _damage.TryChangeDamage(body, damage, interruptsDoAfters: false);
        }

        var interval = LungInterval(functions.Lungs);
        if (interval != 0 && !alreadySuffocating && Due(now, ref functions.NextLungDamage, interval))
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Asphyxiation"] = interval == 4 ? 2 : 1;
            _damage.TryChangeDamage(body, damage, interruptsDoAfters: false);
        }
    }

    private static bool Due(TimeSpan now, ref TimeSpan next, int seconds)
    {
        var interval = TimeSpan.FromSeconds(seconds);
        if (next == TimeSpan.Zero)
        {
            next = now + interval;
            return false;
        }
        if (now < next)
            return false;
        next += interval;
        if (next <= now)
            next = now + interval; // Never apply a burst of catch-up damage after a pause.
        return true;
    }

    public bool HasFatalOrganFailure(EntityUid body)
    {
        if (TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body)
            || !HasComp<DeepLagoonOrganicPhysiologyComponent>(body))
            return false;

        foreach (var (part, _) in _body.GetBodyChildren(body))
        {
            if (!_organic.IsOrganicPart(part))
                continue;
            foreach (var (id, organ) in _body.GetPartOrgans(part))
                if (organ.Body == body && _organic.CanTakeOrganTrauma(id) && organ.SlotId is ("heart" or "brain" or "core")
                    && organ.IntegrityCap > 0 && organ.OrganIntegrity <= 0
                    && !TerminatingOrDeleted(id) && !EntityManager.IsQueuedForDeletion(id))
                    return true;
        }
        return false;
    }
}
