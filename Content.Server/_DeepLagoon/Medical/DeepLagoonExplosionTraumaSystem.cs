// Adapted from ArcaneSS14 TraumaCauseSystem (AGPL-3.0-or-later).
using Content.Shared.FixedPoint;
using Content.Shared._Shitmed.CCVar;
using Robust.Shared.Configuration;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Shitmed.Medical.Surgery.Wounds;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared.Damage;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Damage.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._DeepLagoon.Medical;

public sealed class DeepLagoonExplosionTraumaSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _deepLagoonSurgeryConfig = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private DeepLagoonNerveEffectsSystem _dlNerveEffects = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private TraumaSystem _trauma = default!;
    [Dependency] private SharedBodySystem _body = default!;

    private readonly List<(TraumaTypePrototype Proto, ExplosionCause Cause)> _causes = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BodyComponent, DeepLagoonExplosionDamageAppliedEvent>(OnExplosionDamageApplied);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
        BuildIndex();
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<TraumaTypePrototype>())
            BuildIndex();
    }

    private void BuildIndex()
    {
        _causes.Clear();
        foreach (var proto in _prototypes.EnumeratePrototypes<TraumaTypePrototype>())
        {
            if (proto.Causes == null)
                continue;
            foreach (var cause in proto.Causes)
                if (cause is ExplosionCause explosion)
                    _causes.Add((proto, explosion));
        }
    }

    private void OnExplosionDamageApplied(Entity<BodyComponent> ent, ref DeepLagoonExplosionDamageAppliedEvent args)
    {
        if (!_deepLagoonSurgeryConfig.GetCVar(SurgeryCVars.DeepLagoonSurgeryEnabled)
            || HasComp<GodmodeComponent>(ent.Owner) || Unavailable(ent.Owner)
            || !HasComp<DeepLagoonOrganicPhysiologyComponent>(ent.Owner))
            return;

        if (args.IsProjectile)
        {
            // Rare lodged fragment; piercing damage alone (e.g. a knife) is not enough.
            if (_random.Prob(0.04f))
                TryAttachTrauma(ent.Owner, "Shrapnel", args, null);
            return;
        }

        // A weak blast can still injure hearing; only actual positive blast damage qualifies.
        if (!HasComp<DeepLagoonHearingTraumaComponent>(ent.Owner))
        {
            foreach (var (id, part) in _body.GetBodyChildren(ent.Owner))
            {
                if (part.PartType != global::Content.Shared.Body.Part.BodyPartType.Head
                    || !_dlNerveEffects.IsOrganicPart(id) || HasComp<GodmodeComponent>(id))
                    continue;
                var headDamage = DamageOnPart(args, id)?.GetTotal().Float() ?? 0f;
                if (headDamage > 0 && _random.Prob(Math.Clamp(0.10f + headDamage * 0.009f, 0f, 0.75f)))
                {
                    EnsureComp<DeepLagoonHearingTraumaComponent>(id);
                    EnsureComp<DeepLagoonHearingTraumaComponent>(ent.Owner);
                }
                break;
            }
        }

        foreach (var (proto, cause) in _causes)
        {
            TryAttachTrauma(ent.Owner, proto.ID, args, cause);
        }
    }

    private void TryAttachTrauma(EntityUid body, ProtoId<TraumaTypePrototype> traumaType,
        in DeepLagoonExplosionDamageAppliedEvent hit, ExplosionCause? cause)
    {
        Entity<WoundableComponent>? selected = null;
        EntityUid selectedWound = EntityUid.Invalid;
        var selectedDamage = FixedPoint2.Zero;
        var count = 0;
        foreach (var (id, part) in _body.GetBodyChildren(body))
        {
            if (Unavailable(id) || !TryComp<WoundableComponent>(id, out var woundable)
                || !_dlNerveEffects.IsOrganicPart(id, woundable) || woundable.Wounds == null
                || woundable.WoundableIntegrity <= 0
                || woundable.WoundableSeverity == WoundableSeverity.Severed
                || woundable.WoundableSeverity == WoundableSeverity.Mangled
                || part.Body != body || (cause != null && !cause.PartAllowed(part.PartType))
                || HasComp<GodmodeComponent>(id))
                continue;

            if (hit.PartDamage == null && hit.IsProjectile && hit.TargetPart is { } aimedPart
                && _body.GetTargetBodyPart(part.PartType, part.Symmetry) != aimedPart)
                continue;

            if (DamageOnPart(hit, id) is not { } damage)
                continue;
            var total = damage.GetTotal();
            if (total <= 0 || (cause != null && total < cause.MinDamage))
                continue;

            if (_trauma.HasWoundableTrauma(id, traumaType, woundable))
                continue;

            if (traumaType.Id == "BoneDamage" && (woundable.Bone == null
                || woundable.Bone.ContainedEntities.Count == 0))
                continue;

            EntityUid host = EntityUid.Invalid;
            var severity = FixedPoint2.Zero;
            foreach (var woundUid in woundable.Wounds.ContainedEntities)
            {
                if (Unavailable(woundUid)
                    || !TryComp<WoundComponent>(woundUid, out var wound)
                    || wound.HoldingWoundable != id || wound.IsScar
                    || wound.WoundSeverityPoint <= severity
                    || !HasComp<TraumaInflicterComponent>(woundUid)
                    || (hit.IsProjectile && wound.DamageType != "Piercing")
                    || !damage.DamageDict.TryGetValue(wound.DamageType, out var applied)
                    || applied <= 0)
                    continue;

                host = woundUid;
                severity = wound.WoundSeverityPoint;
            }

            if (!host.IsValid() || !_random.Prob(1f / ++count))
                continue;

            selected = (id, woundable);
            selectedWound = host;
            selectedDamage = total;
        }

        if (selected is not { } target)
            return;

        if (cause != null)
        {
            var chance = cause.Chance;
            if (cause.ScaleWithDamage && cause.MinDamage > 0)
                chance *= (selectedDamage / cause.MinDamage).Float();
            if (traumaType.Id == "BoneDamage" && HasComp<DeepLagoonReinforcedBonesComponent>(body))
                chance *= 0.75f;
            if (traumaType.Id == "Dismemberment" && HasComp<DeepLagoonReinforcedLigamentsComponent>(body))
                chance *= 0.70f;
            if (!_random.Prob(Math.Clamp(chance, 0f, 1f)))
                return;
        }
        _trauma.ApplyTraumaToExistingWound(target, selectedWound, traumaType, 12);
    }

    private static DamageSpecifier? DamageOnPart(in DeepLagoonExplosionDamageAppliedEvent hit, EntityUid part)
    {
        if (hit.PartDamage == null)
            return hit.Damage;
        if (!hit.PartDamage.TryGetValue(part, out var local))
            return null;
        return hit.IsProjectile ? local : local * 2f;
    }

    private bool Unavailable(EntityUid uid)
    {
        return TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid);
    }
}
