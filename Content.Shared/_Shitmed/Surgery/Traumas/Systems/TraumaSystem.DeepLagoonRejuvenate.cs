using System.Linq;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;

namespace Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;

public partial class TraumaSystem
{
    /// <summary>Restore the attached organic anatomy before the vanilla admin heal checks mob state.</summary>
    public void DeepLagoonRejuvenateBody(EntityUid body)
    {
        if (!_net.IsServer || !HasComp<DeepLagoonOrganicPhysiologyComponent>(body)
            || TerminatingOrDeleted(body))
            return;

        foreach (var (part, _) in _body.GetBodyChildren(body).ToArray())
        {
            if (!TryComp<WoundableComponent>(part, out var woundable))
                continue;

            _wound.DeepLagoonRejuvenatePart(part, woundable);
            if (!_dlNerveEffects.IsOrganicPart(part, woundable))
                continue;
            if (woundable.Bone != null)
            {
                foreach (var bone in woundable.Bone.ContainedEntities.ToArray())
                    if (!TerminatingOrDeleted(bone) && TryComp<BoneComponent>(bone, out var boneComp))
                        SetBoneIntegrity(bone, boneComp.IntegrityCap, boneComp);
            }
            foreach (var (organ, comp) in _body.GetPartOrgans(part).ToArray())
            {
                if (comp.Body == body && _dlNerveEffects.CanTakeOrganTrauma(organ))
                    RestoreOrganIntegrity(organ, comp);
            }
            _pain.TryRemovePainFeelsModifier(part, DeepLagoonNerveEffectsSystem.InjuryModifier, part);
            _dlNerveEffects.TrackPart(part);
        }

        if (_consciousness.TryGetNerveSystem(body, out var nerve))
            _pain.RemoveAllPainEffects(nerve.Value);
        UpdateBodyBoneAlert(body);
        _movementSpeed.RefreshMovementSpeedModifiers(body);
    }
}
