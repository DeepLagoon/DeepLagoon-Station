using System.Linq;
using Content.Server.Salvage.Expeditions;
using Content.Shared.Salvage.Expeditions;

namespace Content.Server._DeepLagoon.Voyages;

public sealed partial class SectorExpeditionSystem
{
    private const string MissingSavedPlanet = "Сохранённая планета недоступна. Повторная генерация заблокирована до следующего раунда; обратитесь к администратору";

    private bool SavedPlanetAvailable((string Sector, int Planet) key) => _sleepingPlanets.ContainsKey(key) || _planetMaps.TryGetValue(key, out var map) &&
        !TerminatingOrDeleted(map) && !EntityManager.IsQueuedForDeletion(map) &&
        !EntityManager.System<Content.Server._DeepLagoon.Performance.StagedMapDeletionSystem>().IsPending(map);

    private bool RevisitPlanetAllowed(string sector, int planet) => _createdPlanets.Contains((sector, planet)) &&
        _voyages.WorldSnapshot.Research.GetValueOrDefault(sector)?.Completed.Contains(planet) == true;

    private bool CanRevisitSector(string sector)
    {
        if (!_voyages.RouteGraph.Systems.Any(system => system.Id == sector && system.Known) ||
            !_voyages.WorldSnapshot.Research.TryGetValue(sector, out var progress)) return false;
        foreach (var planet in progress.Completed)
            if (RevisitPlanetAllowed(sector, planet) && SavedPlanetAvailable((sector, planet))) return true;
        return false;
    }

    private void AttachSavedPlanet(Trip trip, EntityUid map)
    {
        var mission = Comp<SalvageExpeditionComponent>(map);
        foreach (var ship in mission.ReturnLocations.Keys.Where(ship => !ShipOnOrApproachingPlanet(ship, map)).ToArray())
            mission.ReturnLocations.Remove(ship);
        // The previous captain may have returned home or started a different planet.
        if (!_trips.TryGetValue(mission.Station, out var source) || source.PlanetMap != map ||
            source.Phase is not (Phase.Planet or Phase.GeneratingPlanet))
        {
            mission.Station = trip.Ship;
            mission.DispatchConsole = trip.Console;
        }
        EnsureComp<SalvageExpeditionDataComponent>(trip.Ship).Enabled = true;
    }
}
