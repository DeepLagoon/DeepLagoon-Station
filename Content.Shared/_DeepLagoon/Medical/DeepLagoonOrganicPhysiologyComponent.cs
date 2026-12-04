using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

/// <summary>Opt-in for organic humanoid physiology, not the robot damage system.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class DeepLagoonOrganicPhysiologyComponent : Component
{
    // Server-only maintenance state. No new global Update or entity query.
    public bool HasMinorOrganDamage;
    public bool WasDead;
    public TimeSpan NextOrganMaintenance;
}
