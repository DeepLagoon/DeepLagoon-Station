using System.Linq;
using Content.Shared._Shitmed.CCVar;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared.Mobs;
using Content.Shared._Shitmed.Medical.Surgery.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared.Body.Organ;
using Content.Shared.FixedPoint;
using Content.Shared.Humanoid;
using Content.Shared.Body.Components;
using Content.Shared.Popups;
using Content.Shared.Stunnable;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;

public partial class TraumaSystem
{
    private const string OrganDamagePainIdentifier = "OrganDamage";

    private static readonly FixedPoint2 OrganDamagePainBudget = 30;

    private void InitOrgans()
    {
        SubscribeLocalEvent<WoundableComponent, OrganIntegrityChangedEventOnWoundable>(OnOrganIntegrityOnWoundableChanged);
        SubscribeLocalEvent<OrganComponent, OrganIntegrityChangedEvent>(OnOrganIntegrityChanged);
        SubscribeLocalEvent<WoundableComponent, OrganDamageSeverityChangedOnWoundable>(OnOrganSeverityChanged);
    }

    #region Event handling

    private void OnOrganIntegrityOnWoundableChanged(Entity<WoundableComponent> bodyPart, ref OrganIntegrityChangedEventOnWoundable args)
    {
        if (args.Organ.Comp.Body is { } body)
            RefreshOrganDamagePain(body, bodyPart.Owner);
    }

    internal void RefreshOrganDamagePain(EntityUid body, EntityUid part)
    {
        if (TerminatingOrDeleted(body) || TerminatingOrDeleted(part) || !HasComp<WoundableComponent>(part)
            || !_consciousness.TryGetNerveSystem(body, out var nerveSys))
            return;

        var totalIntegrity = FixedPoint2.Zero;
        var totalIntegrityCap = FixedPoint2.Zero;
        foreach (var (_, organ) in _body.GetPartOrgans(part))
        {
            if (organ.Body != body)
                continue;

            totalIntegrity += organ.OrganIntegrity;
            totalIntegrityCap += organ.IntegrityCap;
        }

        var damageFraction = totalIntegrityCap > 0
            ? (totalIntegrityCap - totalIntegrity) / totalIntegrityCap
            : FixedPoint2.Zero;
        var organPain = damageFraction * OrganDamagePainBudget;
        if (organPain <= 0)
        {
            _pain.TryRemovePainModifier(nerveSys.Value, part, OrganDamagePainIdentifier, nerveSys.Value.Comp);
            return;
        }

        if (!_pain.TryChangePainModifier(
                nerveSys.Value,
                part,
                OrganDamagePainIdentifier,
                organPain,
                nerveSys.Value.Comp))
        {
            _pain.TryAddPainModifier(
                nerveSys.Value,
                part,
                OrganDamagePainIdentifier,
                organPain,
                PainDamageTypes.TraumaticPain,
                nerveSys.Value.Comp);
        }
    }

    private void OnOrganIntegrityChanged(Entity<OrganComponent> organ, ref OrganIntegrityChangedEvent args)
    {
        if (organ.Comp.Body == null)
            return;

        if (_net.IsServer)
            EntityManager.System<DeepLagoonOrganExposureSystem>().RefreshFunctions(organ.Comp.Body.Value);

        // A destroyed vital organ kills by mob state, not by artificial body damage.
        if (_net.IsServer && args.NewIntegrity <= 0
            && EntityManager.System<DeepLagoonOrganExposureSystem>().HasFatalOrganFailure(organ.Comp.Body.Value)
            && !_mobState.IsDead(organ.Comp.Body.Value))
            _mobState.ChangeMobState(organ.Comp.Body.Value, MobState.Dead);

        if (args.NewIntegrity < organ.Comp.IntegrityCap || !TryGetBodyTraumas(organ.Comp.Body.Value, out var traumas, OrganDamage))
            return;

        foreach (var trauma in traumas.Where(trauma => trauma.Comp.TraumaTarget == organ))
        {
            RemoveTrauma(trauma);
        }
    }

    private void OnOrganSeverityChanged(Entity<WoundableComponent> bodyPart, ref OrganDamageSeverityChangedOnWoundable args)
    {
        var body = args.Organ.Comp.Body;
        if (body == null
            || !_dlNerveEffects.IsOrganicOrgan(args.Organ.Owner)
            || args.NewSeverity < args.OldSeverity)
            return;

        _popup.PopupClient(Loc.GetString($"popup-trauma-OrganDamage-{args.NewSeverity.ToString()}", ("part", bodyPart)),
            body.Value,
            body.Value,
            PopupType.SmallCaution);

        if (args.NewSeverity != OrganSeverity.Destroyed)
            return;

        if (_consciousness.TryGetNerveSystem(body.Value, out var nerveSys)
            && !_mobState.IsDead(body.Value))
        {
            var sex = Sex.Unsexed;
            if (TryComp<HumanoidAppearanceComponent>(body, out var humanoid))
                sex = humanoid.Sex;

            if (nerveSys.Value.Comp.OrganDestructionReflexSounds.TryGetValue(sex, out var reflexSound))
                _pain.PlayPainSoundWithCleanup(
                    body.Value,
                    nerveSys.Value.Comp,
                    reflexSound,
                    AudioParams.Default.WithVolume(6f));

            _stun.TryParalyze(
                body.Value,
                nerveSys.Value.Comp.OrganDamageStunTime,
                true);
            _stun.TrySlowdown(
                body.Value,
                nerveSys.Value.Comp.OrganDamageStunTime * _cfg.GetCVar(SurgeryCVars.OrganTraumaSlowdownTimeMultiplier),
                true,
                _cfg.GetCVar(SurgeryCVars.OrganTraumaWalkSpeedSlowdown),
                _cfg.GetCVar(SurgeryCVars.OrganTraumaRunSpeedSlowdown));
        }

        // Keep destroyed organic organs in their slots so they can be diagnosed
        // and restored. Do not create a zero-severity host wound for brain death.
        if (HasComp<DeepLagoonOrganicPhysiologyComponent>(body.Value)
            && EntityManager.System<DeepLagoonNerveEffectsSystem>().IsOrganicPart(bodyPart.Owner, bodyPart.Comp))
        {
            _audio.PlayPvs(args.Organ.Comp.OrganDestroyedSound, body.Value);
            return;
        }

        if (TryGetWoundableTrauma(bodyPart, out var traumas, OrganDamage, bodyPart))
        {
            foreach (var trauma in traumas)
            {
                if (trauma.Comp.TraumaTarget != args.Organ)
                    continue;

                RemoveTrauma(trauma);
            }
        }

        _audio.PlayPvs(args.Organ.Comp.OrganDestroyedSound, body.Value);

        if (TryComp<OrganDeathTraumaComponent>(args.Organ, out var deathTrauma)
            && !HasOrganTrauma(bodyPart, args.Organ, deathTrauma.Trauma))
            TryInflictOrganTrauma(bodyPart, args.Organ, deathTrauma.Trauma, args.Organ.Comp.IntegrityCap);

        if (args.Organ.Comp.Indestructible)
            return;

        _body.RemoveOrgan(args.Organ, args.Organ.Comp);

        if (_net.IsServer)
            QueueDel(args.Organ);
    }

    private bool HasOrganTrauma(EntityUid woundable, EntityUid organ, ProtoId<TraumaTypePrototype> traumaType)
    {
        if (!TryGetWoundableTrauma(woundable, out var traumas, traumaType))
            return false;

        foreach (var trauma in traumas)
        {
            if (trauma.Comp.TraumaTarget == organ)
                return true;
        }

        return false;
    }

    /// <summary>Heal only mild damage. Never repair a severely injured organ here.</summary>
    public void HealMinorOrganDamage(EntityUid uid, OrganComponent organ)
    {
        if (!_net.IsServer || !_dlNerveEffects.IsOrganicOrgan(uid) || organ.IntegrityCap <= 0 || organ.OrganIntegrity >= organ.IntegrityCap
            || organ.OrganIntegrity < organ.IntegrityCap * 0.9f || TerminatingOrDeleted(uid))
            return;

        HealOrganicOrganDamage(uid, organ, FixedPoint2.Max(FixedPoint2.New(0.01f), organ.IntegrityCap * 0.005f));
    }

    public void HealOrganicOrganDamage(EntityUid uid, OrganComponent organ, FixedPoint2 amount)
    {
        if (!_net.IsServer || !_dlNerveEffects.IsOrganicOrgan(uid) || organ.OrganIntegrity <= 0
            || organ.OrganIntegrity >= organ.IntegrityCap || amount <= 0)
            return;

        var remaining = FixedPoint2.Min(organ.IntegrityCap - organ.OrganIntegrity, amount);
        // Removing a modifier may remove its associated trauma; take a snapshot.
        foreach (var (key, value) in organ.IntegrityModifiers.ToArray())
        {
            if (remaining <= 0 || TerminatingOrDeleted(uid))
                break;
            if (value <= 0)
                continue;
            var healed = FixedPoint2.Min(value, remaining);
            if (TryChangeOrganDamageModifier(uid, -healed, key.Item2, key.Item1, organ))
                remaining -= healed;
        }
    }

    public void RestoreOrganIntegrity(EntityUid uid, OrganComponent? organ = null)
    {
        if (!Resolve(uid, ref organ))
            return;

        organ.IntegrityModifiers.Clear();
        UpdateOrganIntegrity(uid, organ);
    }

    #endregion

    #region Public API
    public bool TryCreateOrganDamageModifier(EntityUid uid,
        FixedPoint2 severity,
        EntityUid effectOwner,
        string identifier,
        OrganComponent? organ = null)
    {
        if (severity == 0
            || !Resolve(uid, ref organ))
            return false;

        if (!organ.IntegrityModifiers.TryAdd((identifier, effectOwner), severity))
            return false;

        UpdateOrganIntegrity(uid, organ);

        return true;
    }

    public bool TrySetOrganDamageModifier(EntityUid uid,
        FixedPoint2 severity,
        EntityUid effectOwner,
        string identifier,
        OrganComponent? organ = null)
    {
        if (severity == 0
            || !Resolve(uid, ref organ))
            return false;

        organ.IntegrityModifiers[(identifier, effectOwner)] = severity;
        UpdateOrganIntegrity(uid, organ);

        return true;
    }

    // Arcane-Start
    /// <summary>
    ///     Whether a non-brain organ inside the given part is damaged or still carries integrity modifiers.
    /// </summary>
    public bool HasOrganDamage(EntityUid part)
    {
        return _body.GetPartOrgans(part).Any(o => !HasComp<BrainComponent>(o.Id)
            && (o.Component.OrganIntegrity < o.Component.IntegrityCap
                || o.Component.IntegrityModifiers.Values.Any(v => v > 0)));
    }
    // Arcane-End

    public bool TryChangeOrganDamageModifier(EntityUid uid,
        FixedPoint2 change,
        EntityUid effectOwner,
        string identifier,
        OrganComponent? organ = null)
    {
        if (change == 0
            || !Resolve(uid, ref organ))
            return false;

        if (!organ.IntegrityModifiers.TryGetValue((identifier, effectOwner), out var value))
            return false;

        // Arcane-Start
        if (value + change <= 0)
            return TryRemoveOrganDamageModifier(uid, effectOwner, identifier, organ);
        // Arcane-End

        organ.IntegrityModifiers[(identifier, effectOwner)] = value + change;
        UpdateOrganIntegrity(uid, organ);

        return true;
    }

    public bool TryRemoveOrganDamageModifier(EntityUid uid,
        EntityUid effectOwner,
        string identifier,
        OrganComponent? organ = null)
    {
        if (!Resolve(uid, ref organ))
            return false;

        if (!organ.IntegrityModifiers.Remove((identifier, effectOwner)))
            return false;

        if (TryComp<TraumaComponent>(effectOwner, out var traumaComp))
            RemoveTrauma((effectOwner, traumaComp));

        UpdateOrganIntegrity(uid, organ);
        return true;
    }

    #endregion

    #region Private API

    private void UpdateOrganIntegrity(EntityUid uid, OrganComponent organ)
    {
        var oldIntegrity = organ.OrganIntegrity;

        var totalDamage = FixedPoint2.Zero;
        foreach (var modifier in organ.IntegrityModifiers)
            totalDamage += modifier.Value;

        organ.OrganIntegrity = FixedPoint2.Clamp(organ.IntegrityCap - totalDamage, 0, organ.IntegrityCap);

        _container.TryGetContainingContainer((uid, Transform(uid), MetaData(uid)), out var container);

        if (oldIntegrity != organ.OrganIntegrity)
        {
            var ev = new OrganIntegrityChangedEvent(oldIntegrity, organ.OrganIntegrity);
            RaiseLocalEvent(uid, ref ev);

            if (container != null)
            {
                var ev1 = new OrganIntegrityChangedEventOnWoundable((uid, organ), oldIntegrity, organ.OrganIntegrity);
                RaiseLocalEvent(container.Owner, ref ev1);
            }
        }

        organ.SortedIntegrityThresholds ??= organ.IntegrityThresholds.OrderBy(kv => kv.Value).ToArray();

        var nearestSeverity = organ.SortedIntegrityThresholds.Length > 0
            ? organ.SortedIntegrityThresholds[^1].Key
            : organ.OrganSeverity;
        foreach (var (severity, value) in organ.SortedIntegrityThresholds)
        {
            if (organ.OrganIntegrity > value)
                continue;

            nearestSeverity = severity;
            break;
        }

        if (nearestSeverity != organ.OrganSeverity)
        {
            var ev = new OrganDamageSeverityChanged(organ.OrganSeverity, nearestSeverity);
            RaiseLocalEvent(uid, ref ev);
            if (container != null)
            {
                var ev1 = new OrganDamageSeverityChangedOnWoundable((uid, organ), organ.OrganSeverity, nearestSeverity);
                RaiseLocalEvent(container.Owner, ref ev1);
            }
        }

        organ.OrganSeverity = nearestSeverity;
        Dirty(uid, organ);
    }

    #endregion
}
