using Content.Server.Lathe.Components;
using Content.Shared.Lathe;

namespace Content.Server.Lathe;

public sealed partial class LatheSystem
{
    // The server always checks the real capability. Clients use the replicated projection
    // because LatheHeatProducing is server-only; runtime upgrade kits add/replace that component.
    protected override bool CanAcceptThermogel(Entity<LatheComponent> ent) =>
        TryComp<LatheHeatProducingComponent>(ent.Owner, out var heat) && heat.EnergyPerSecond > 0;

    private void OnThermogelHeatStartup(Entity<LatheHeatProducingComponent> ent, ref ComponentStartup args) =>
        SetThermogelCompatibility(ent.Owner, ent.Comp.EnergyPerSecond > 0);

    private void OnThermogelHeatShutdown(Entity<LatheHeatProducingComponent> ent, ref ComponentShutdown args) =>
        SetThermogelCompatibility(ent.Owner, false);

    private void SetThermogelCompatibility(EntityUid uid, bool compatible)
    {
        if (TerminatingOrDeleted(uid) || !TryComp<LatheComponent>(uid, out var lathe) ||
            lathe.ThermogelCompatible == compatible)
            return;

        lathe.ThermogelCompatible = compatible;
        DirtyField(uid, lathe, nameof(LatheComponent.ThermogelCompatible));
    }
}
