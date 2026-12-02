using Content.Shared._Shitmed.Targeting;

namespace Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;

public partial class WoundSystem
{
    public Dictionary<TargetBodyPart, TargetIntegrity>
        GetCompatibleBodyStatus(EntityUid body)
    {
        var result = new Dictionary<TargetBodyPart, TargetIntegrity>();

        foreach (var (part, severity) in GetWoundableStatesOnBodyPainFeels(body))
        {
            result[part] = severity switch
            {
                WoundableSeverity.Healthy => TargetIntegrity.Healthy,
                WoundableSeverity.Minor => TargetIntegrity.LightlyWounded,
                WoundableSeverity.Moderate => TargetIntegrity.ModeratelyWounded,
                WoundableSeverity.Severe => TargetIntegrity.HeavilyWounded,
                WoundableSeverity.Critical => TargetIntegrity.CriticallyWounded,
                WoundableSeverity.Mangled => TargetIntegrity.CriticallyWounded,
                WoundableSeverity.Severed => TargetIntegrity.Severed,
                _ => TargetIntegrity.Healthy
            };
        }

        if (result.TryGetValue(TargetBodyPart.Torso, out var torso))
            result[TargetBodyPart.Groin] = torso;

        return result;
    }
}