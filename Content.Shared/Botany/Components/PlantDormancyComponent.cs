using Robust.Shared.GameStates;

namespace Content.Shared.Botany.Components;

/// <summary>Living specimen only. Seed snapshots inherit learned nodes, never this clock.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class PlantDormancyComponent : Component
{
    [DataField, AutoNetworkedField] public bool Sleeping;
    [DataField, AutoNetworkedField] public int WakeAge;

    public static bool NeedsSleep(float water, float nutrition, bool heat, bool pressure) =>
        water <= 10f || nutrition <= 5f || heat || pressure;

    public bool Transition(bool sleep, int age)
    {
        if (Sleeping == sleep)
            return false;
        Sleeping = sleep;
        if (!sleep)
            WakeAge = age;
        return true;
    }

    public int GrowthAge(int age) => Math.Max(0, age - WakeAge);
}
