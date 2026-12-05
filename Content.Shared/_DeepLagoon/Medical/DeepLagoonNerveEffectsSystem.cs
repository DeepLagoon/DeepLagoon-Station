using Content.Shared._Shitmed.Medical.Surgery.Pain.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared.Body.Part;
using Content.Shared.Buckle.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Robust.Shared.Network;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Shared._DeepLagoon.Medical;

/// <summary>Structural nerve injuries only; analgesia is not a nerve injury.</summary>
public sealed class DeepLagoonNerveEffectsSystem : EntitySystem
{
    public const string InjuryModifier = "DeepLagoonNerveDamage";
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MobStateSystem _mob = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;

    public override void Initialize()
    {
        base.Initialize();
        // A new component/event pair avoids duplicate subscriptions on BodyComponent.
        SubscribeLocalEvent<DeepLagoonNerveEffectsComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
    }

    public bool IsOrganicPart(EntityUid part, WoundableComponent? woundable = null)
    {
        return !TerminatingOrDeleted(part)
            && !EntityManager.IsQueuedForDeletion(part)
            && TryComp<BodyPartComponent>(part, out var partComp)
            && partComp.Body is { } body
            && !TerminatingOrDeleted(body)
            && !EntityManager.IsQueuedForDeletion(body)
            && HasComp<DeepLagoonOrganicPhysiologyComponent>(body)
            && !HasComp<global::Content.Shared._Shitmed.Cybernetics.CyberneticsComponent>(part)
            && TryComp<global::Content.Shared.Damage.DamageableComponent>(part, out var damageable)
            && damageable.DamageContainerID?.Id == "OrganicPart"
            && Resolve(part, ref woundable, false)
            && woundable.AllowWounds && woundable.CanBleed
            && woundable.DamageContainerID?.Id == "OrganicPart";
    }

    public bool IsOrganicOrgan(EntityUid organ)
    {
        return !TerminatingOrDeleted(organ)
            && !EntityManager.IsQueuedForDeletion(organ)
            && !HasComp<global::Content.Shared._Shitmed.Cybernetics.CyberneticsComponent>(organ)
            && !HasComp<DeepLagoonNonOrganicOrganComponent>(organ);
    }

    // Artificial organs can suffer structural trauma, but not biological exposure or decay.
    public bool CanTakeOrganTrauma(EntityUid organ)
    {
        return !TerminatingOrDeleted(organ) && !EntityManager.IsQueuedForDeletion(organ);
    }

    // Re-evaluate only the patient whose anatomy was changed, after the body system finishes attaching/detaching.
    public void RefreshAnatomy(EntityUid body)
    {
        if (!_net.IsServer || !body.IsValid() || TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body)
            || !HasComp<DeepLagoonOrganicPhysiologyComponent>(body))
            return;

        var bodySystem = EntityManager.System<global::Content.Shared.Body.Systems.SharedBodySystem>();
        foreach (var (part, _) in bodySystem.GetBodyChildren(body))
        {
            if (IsOrganicPart(part) && (GetInjury(part) > 0f || GetFracturePenalty(part) > 0f))
                EnsureComp<DeepLagoonNerveEffectsComponent>(body).Parts.Add(part);
        }
        if (TryComp<DeepLagoonNerveEffectsComponent>(body, out var effects))
            Recalculate(body, effects, false);

        EntityManager.System<DeepLagoonOrganExposureSystem>().RefreshFunctions(body);
        RefreshHeadTrauma(body);
    }

    public void RefreshHeadTrauma(EntityUid body)
    {
        if (!_net.IsServer || TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body)
            || !HasComp<DeepLagoonOrganicPhysiologyComponent>(body))
            return;

        var jaw = false;
        var hearing = false;
        foreach (var (id, part) in EntityManager.System<global::Content.Shared.Body.Systems.SharedBodySystem>().GetBodyChildren(body))
        {
            if (part.PartType != BodyPartType.Head || !IsOrganicPart(id))
                continue;
            jaw |= HasComp<DeepLagoonJawFractureComponent>(id);
            hearing |= HasComp<DeepLagoonHearingTraumaComponent>(id);
        }
        if (jaw)
            EnsureComp<DeepLagoonJawFractureComponent>(body);
        else
            RemComp<DeepLagoonJawFractureComponent>(body);
        if (hearing)
            EnsureComp<DeepLagoonHearingTraumaComponent>(body);
        else
            RemComp<DeepLagoonHearingTraumaComponent>(body);
    }

    public float GetInjury(EntityUid part)
    {
        if (!TryComp<NerveComponent>(part, out var nerve)
            || !nerve.PainFeelingModifiers.TryGetValue((part, InjuryModifier), out var modifier))
            return 0f;
        return Math.Clamp(-(float) modifier.Change, 0f, 1f);
    }

    public void TrackPart(EntityUid part)
    {
        if (_net.IsClient || !TryComp<BodyPartComponent>(part, out var partComp)
            || partComp.Body is not { } body || TerminatingOrDeleted(body))
            return;

        if (IsOrganicPart(part) && (GetInjury(part) > 0f || GetFracturePenalty(part) > 0f))
            EnsureComp<DeepLagoonNerveEffectsComponent>(body).Parts.Add(part);
        if (TryComp<DeepLagoonNerveEffectsComponent>(body, out var effects))
            Recalculate(body, effects, false);
    }

    // Called after the existing bloodstream interval check, not from a new Update().
    public void ProcessSymptoms(EntityUid body)
    {
        if (_net.IsClient || !TryComp<DeepLagoonNerveEffectsComponent>(body, out var effects))
            return;
        var roll = _mob.IsAlive(body) && _timing.CurTime >= effects.NextReflex;
        if (roll)
            effects.NextReflex = _timing.CurTime + TimeSpan.FromSeconds(10);
        Recalculate(body, effects, roll);
    }

    private float GetFracturePenalty(EntityUid part)
    {
        if (!TryComp<WoundableComponent>(part, out var woundable) || woundable.Bone == null)
            return 0f;

        var penalty = 0f;
        foreach (var bone in woundable.Bone.ContainedEntities)
        {
            if (!TryComp<BoneComponent>(bone, out var comp) || TerminatingOrDeleted(bone))
                continue;
            penalty = MathF.Max(penalty, comp.BoneSeverity switch
            {
                BoneSeverity.Cracked => 0.02f,
                BoneSeverity.Broken => 0.04f,
                _ => 0f,
            });
        }
        return penalty;
    }

    private void Recalculate(EntityUid body, DeepLagoonNerveEffectsComponent effects, bool roll)
    {
        float torso = 0f, leftArm = 0f, rightArm = 0f, leftLeg = 0f, rightLeg = 0f;
        var fracturePenalty = 0f;
        // Pruning is restricted to damaged parts of this one patient.
        effects.Parts.RemoveWhere(part => !IsOrganicPart(part)
            || !TryComp<BodyPartComponent>(part, out var pc) || pc.Body != body
            || (GetInjury(part) <= 0f && GetFracturePenalty(part) <= 0f));
        foreach (var part in effects.Parts)
        {
            if (!TryComp<BodyPartComponent>(part, out var pc))
                continue;
            fracturePenalty += GetFracturePenalty(part);
            var impairment = Math.Clamp((GetInjury(part) - 0.3f) / 0.7f, 0f, 1f);
            switch (pc.PartType)
            {
                case BodyPartType.Torso:
                    torso = MathF.Max(torso, impairment);
                    break;
                case BodyPartType.Arm:
                case BodyPartType.Hand:
                    if (pc.Symmetry == BodyPartSymmetry.Left) leftArm = MathF.Max(leftArm, impairment);
                    if (pc.Symmetry == BodyPartSymmetry.Right) rightArm = MathF.Max(rightArm, impairment);
                    break;
                case BodyPartType.Leg:
                case BodyPartType.Foot:
                    if (pc.Symmetry == BodyPartSymmetry.Left) leftLeg = MathF.Max(leftLeg, impairment);
                    if (pc.Symmetry == BodyPartSymmetry.Right) rightLeg = MathF.Max(rightLeg, impairment);
                    break;
            }
        }
        // At most 6% per leg from nerve injury (12% total), separately from fractures.
        var speed = (1f - 0.06f * (leftLeg + rightLeg)) * (1f - MathF.Min(0.16f, fracturePenalty));
        if (effects.SpeedMultiplier != speed)
        {
            effects.SpeedMultiplier = speed;
            Dirty(body, effects);
            _movement.RefreshMovementSpeedModifiers(body);
        }
        if (effects.Parts.Count == 0)
        {
            RemComp<DeepLagoonNerveEffectsComponent>(body);
            return;
        }
        if (!roll)
            return;

        // Standing-state only, no stun/paralyze/knockdown timer and no forced hand drop.
        if (torso > 0f && !_standing.IsDown(body)
            && (!TryComp<BuckleComponent>(body, out var buckle) || buckle.BuckledTo == null)
            && _random.Prob(0.06f * torso))
            _standing.Down(body, dropHeldItems: false);

        // One involuntary drop at most per check, from the affected side only.
        foreach (var item in _hands.EnumerateHeld(body))
        {
            if (!_hands.IsHolding(body, item, out var hand))
                continue;
            var chance = hand.Location switch
            {
                HandLocation.Left => leftArm * 0.08f,
                HandLocation.Right => rightArm * 0.08f,
                _ => 0f,
            };
            if (chance > 0f && _random.Prob(chance))
            {
                _hands.TryDrop(body, item);
                break;
            }
        }
    }

    private void OnRefreshSpeed(EntityUid uid, DeepLagoonNerveEffectsComponent component, RefreshMovementSpeedModifiersEvent args)
    {
        args.ModifySpeed(component.SpeedMultiplier, component.SpeedMultiplier);
    }
}
