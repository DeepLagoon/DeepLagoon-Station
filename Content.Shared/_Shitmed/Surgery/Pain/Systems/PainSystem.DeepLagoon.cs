using Content.Shared._DeepLagoon.Medical;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Components;
using Content.Shared.Body.Organ;
using Content.Shared.Traits.Assorted;

namespace Content.Shared._Shitmed.Medical.Surgery.Pain.Systems;

public sealed partial class PainSystem
{
    // One suppression rule for wound pain, trauma symptoms and acute impact pain.
    // Physical injury, blood loss and fracture movement penalties are independent.
    public float GetPainMultiplier(EntityUid body)
    {
        if (HasComp<PainNumbnessComponent>(body)
            || TryComp<DeepLagoonAcutePainComponent>(body, out var acute) && _timing.CurTime < acute.ShockUntil)
            return 0f;

        var remaining = TryComp<DeepLagoonAnalgesiaComponent>(body, out var analgesia)
            ? 1f - Math.Clamp(analgesia.PainRelief, 0f, 1f) : 1f;
        if (HasComp<DeepLagoonReducedPainSensitivityComponent>(body))
            remaining *= DeepLagoonReducedPainSensitivityComponent.Multiplier;
        return remaining;
    }

    public void RefreshPainRelief(EntityUid body)
    {
        if (!_net.IsServer || !_consciousness.TryGetNerveSystem(body, out var nerve))
            return;

        UpdateNerveSystemPain(nerve.Value.Owner, nerve.Value.Comp);
        // A change in sensitivity is not a new impact, even when medication wears off.
        nerve.Value.Comp.LastPainThreshold = nerve.Value.Comp.Pain;
        if (nerve.Value.Comp.PainReliefMultiplier == 0f)
            CleanupSounds(nerve.Value.Comp);
        Dirty(nerve.Value.Owner, nerve.Value.Comp);
    }

    private float GetNervePainMultiplier(EntityUid nerve) =>
        TryComp<OrganComponent>(nerve, out var organ) && organ.Body is { } body
            ? GetPainMultiplier(body) : 1f;
}
