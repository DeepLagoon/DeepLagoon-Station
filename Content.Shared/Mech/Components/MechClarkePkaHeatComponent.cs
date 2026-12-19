using Robust.Shared.GameStates;

namespace Content.Shared.Mech.Components;

/// <summary>Heat display snapshot for a kinetic accelerator mounted on the Clarke.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MechClarkePkaHeatComponent : Component
{
    [AutoNetworkedField] public float Fraction;
    [AutoNetworkedField] public float Dissipation;
    [AutoNetworkedField] public TimeSpan SampleAt;
    [AutoNetworkedField] public TimeSpan CoolingUntil;

    public bool IsCooling(TimeSpan now) => now < CoolingUntil;

    public float HeatAt(TimeSpan now)
    {
        if (CoolingUntil > SampleAt)
        {
            var remaining = Math.Clamp((CoolingUntil - now).TotalSeconds / (CoolingUntil - SampleAt).TotalSeconds, 0, 1);
            return Fraction * (float) remaining;
        }

        return Math.Clamp(Fraction - Dissipation * (float) Math.Max(0d, (now - SampleAt).TotalSeconds), 0f, 1f);
    }
}
