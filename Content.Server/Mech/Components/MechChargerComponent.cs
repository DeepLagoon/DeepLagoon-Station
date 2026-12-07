using Content.Shared.Mech;

namespace Content.Server.Mech.Components;

[RegisterComponent]
public sealed partial class MechChargerComponent : Component
{
    [DataField]
    public float Range = 2.5f;

    [DataField]
    public float BaseChargeRate = 50f;

    [DataField]
    public float ChargeRatePerTier = 10f;

    [DataField]
    public float IdlePower = 200f;

    [DataField]
    public float BaseActivePower = 10000f;

    public float CapacitorTier = 1f;
    public int ChargingCount;
    public MechChargerState? State;
}
