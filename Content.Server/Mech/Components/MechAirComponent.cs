using Content.Shared.Atmos;

namespace Content.Server.Mech.Components;

[RegisterComponent]
public sealed partial class MechAirComponent : Component
{
    //TODO: this doesn't support a tank implant for mechs or anything like that
    [DataField, ViewVariables(VVAccess.ReadWrite)]
    public GasMixture Air = CreateCabinAir();

    private static GasMixture CreateCabinAir()
    {
        var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
        air.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
        air.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
        return air;
    }
}
