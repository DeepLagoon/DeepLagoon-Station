using Content.Server._DeepLagoon.Voyages;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
namespace Content.Server.Salvage;
public sealed partial class SalvageSystem
{
    public bool IsExpeditionFtlBusy(EntityUid ship) =>
        TryComp<FTLComponent>(ship, out var ftl) && ftl.State != FTLState.Cooldown;

    public void ClearPlanetLandingCooldown(EntityUid ship)
    {
        if (TryComp<FTLComponent>(ship, out var ftl) && ftl.State == FTLState.Cooldown)
            RemComp<FTLComponent>(ship);
    }

    /// <summary>Runs the regular generation, objectives, loot, rewards and departure hooks from an orbit.</summary>
    public void BeginSectorPlanet(EntityUid ship, EntityUid console, SalvageMissionParams parameters)
    {
        var data = EnsureComp<SalvageExpeditionDataComponent>(ship);
        if (data.Claimed || IsExpeditionFtlBusy(ship) || IsExpeditionShuttleDocked(ship))
            throw new InvalidOperationException("Шаттл занят, находится в БСС или пристыкован");
        data.Enabled = true; data.Missions.Clear(); data.Missions[parameters.Index] = parameters;
        // Claimed already blocks new offers during generation and landing. Once the ship
        // leaves, replace the sector-only mission before it can become a classic offer.
        data.ActiveMission = parameters.Index;
        data.NextOffer = _timing.CurTime;
        SpawnMission(parameters, ship, console, null); UpdateConsoles(ship, data);
    }
}
