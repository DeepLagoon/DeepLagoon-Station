using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared.Body.Part;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared.Body.Organ;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Robust.Shared.Prototypes;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Tools;
using Content.Shared.Stacks;

namespace Content.Shared._Shitmed.Medical.Surgery;

public abstract partial class SharedSurgerySystem
{
    [Dependency] private TraumaSystem _dlTrauma = default!;
    [Dependency] private DeepLagoonNerveEffectsSystem _dlNerveEffects = default!;
    [Dependency] private SharedStackSystem _repairStacks = default!;

    private void InitializeTraumaTreatment()
    {
        SubscribeLocalEvent<DeepLagoonTraumaRepairConditionComponent, SurgeryValidEvent>(OnDlTraumaValid);
        SubSurgery<DeepLagoonTraumaRepairStepComponent>(OnDlTraumaStep, OnDlTraumaCheck);
    }

    private void OnDlTraumaValid(Entity<DeepLagoonTraumaRepairConditionComponent> ent, ref SurgeryValidEvent args)
    {
        if (!TryComp<BodyPartComponent>(args.Part, out var part) || part.Body != args.Body
            || !_dlNerveEffects.IsOrganicPart(args.Part)
            || !HasDlRepairableTrauma(args.Part, ent.Comp.TraumaType, ent.Comp.Mechanical))
            args.Cancelled = true;
    }

    private void OnDlTraumaStep(Entity<DeepLagoonTraumaRepairStepComponent> ent, ref SurgeryStepEvent args)
    {
        if (!_net.IsServer || !_dlNerveEffects.IsOrganicPart(args.Part)
            || !TryComp<BodyPartComponent>(args.Part, out var part) || part.Body != args.Body)
            return;

        if (ent.Comp.TraumaType.Id == "OrganDamage")
        {
            if (ent.Comp.Mechanical && !HasComp<DeepLagoonAutodocComponent>(args.User))
            {
                if (!HasDlRepairableTrauma(args.Part, ent.Comp.TraumaType, true))
                    return;

                var supplied = false;
                foreach (var tool in args.Tools)
                {
                    if (!HasComp<OrganRepairCableComponent>(tool) || !_repairStacks.Use(tool, 1))
                        continue;

                    supplied = true;
                    break;
                }
                if (!supplied)
                    return;
            }

            foreach (var (organ, organComp) in _body.GetPartOrgans(args.Part))
                if (NeedsOrganRepair(organ, organComp, ent.Comp.Mechanical))
                    _dlTrauma.RestoreOrganIntegrity(organ, organComp);
            return;
        }

        if (ent.Comp.TraumaType.Id == "BoneDamage")
        {
            if (!TryComp<WoundableComponent>(args.Part, out var woundable) || woundable.Bone == null)
                return;

            foreach (var bone in woundable.Bone.ContainedEntities)
                if (!TerminatingOrDeleted(bone) && TryComp<BoneComponent>(bone, out var boneComp)
                    && boneComp.BoneIntegrity < boneComp.IntegrityCap)
                    _dlTrauma.SetBoneIntegrity(bone, boneComp.IntegrityCap, boneComp);
            _dlNerveEffects.TrackPart(args.Part);
            return;
        }

        if (!_dlTrauma.TryGetWoundableTrauma(args.Part, out var traumas, ent.Comp.TraumaType))
            return;

        // TryGetWoundableTrauma returns a snapshot; removal may change the containers.
        foreach (var trauma in traumas)
        {
            if (TerminatingOrDeleted(trauma.Owner) || EntityManager.IsQueuedForDeletion(trauma.Owner))
                continue;

            _dlTrauma.RemoveTrauma(trauma);
        }
    }

    private void OnDlTraumaCheck(Entity<DeepLagoonTraumaRepairStepComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        if (HasDlRepairableTrauma(args.Part, ent.Comp.TraumaType, ent.Comp.Mechanical))
            args.Cancelled = true;
    }

    private bool NeedsOrganRepair(EntityUid organ, OrganComponent component, bool mechanical) =>
        _dlNerveEffects.CanTakeOrganTrauma(organ)
        && _dlNerveEffects.IsOrganicOrgan(organ) != mechanical
        && component.OrganIntegrity < component.IntegrityCap;

    private bool HasDlRepairableTrauma(EntityUid part, ProtoId<TraumaTypePrototype> traumaType, bool mechanical)
    {
        if (traumaType.Id == "OrganDamage")
        {
            foreach (var (id, organ) in _body.GetPartOrgans(part))
                if (NeedsOrganRepair(id, organ, mechanical))
                    return true;
            return false;
        }

        if (traumaType.Id != "BoneDamage")
            return _dlTrauma.HasWoundableTrauma(part, traumaType);

        if (!TryComp<WoundableComponent>(part, out var woundable) || woundable.Bone == null)
            return false;

        foreach (var bone in woundable.Bone.ContainedEntities)
            if (TryComp<BoneComponent>(bone, out var boneComp) && boneComp.BoneIntegrity < boneComp.IntegrityCap)
                return true;

        return false;
    }
}
