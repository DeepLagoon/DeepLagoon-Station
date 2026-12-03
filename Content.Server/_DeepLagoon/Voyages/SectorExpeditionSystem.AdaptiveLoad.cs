using System.Threading.Tasks;
using Content.Shared._DeepLagoon.Voyages;

namespace Content.Server._DeepLagoon.Voyages;

public sealed partial class SectorExpeditionSystem
{
    private void CancelQueuedPlanetPreparation(Trip trip)
    {
        if (!_salvage.CancelDeferredGeneration(trip.Ship)) return;
        var planet = trip.Planet;
        _planetLaunching.Remove((PlanetSessionKey(trip), planet));
        trip.Phase = Phase.Orbit; trip.PlanetMap = null;
        if (!trip.LocalPlanet) _ = ReleaseQueuedPlanetLease(trip.Cycle, trip.Sector, planet, trip.Id);
    }

    private async Task ReleaseQueuedPlanetLease(Guid cycle, string sector, int planet, Guid trip)
    {
        try
        {
            await _db.LeaseSectorPlanetAsync(cycle, sector, planet,
                SectorResearchDefinition.Count(sector, _voyages.WorldSnapshot.Seed), trip, _run, true);
        }
        catch (Exception e) { Log.Warning($"Queued planet lease release deferred: {e.Message}"); }
    }
}
