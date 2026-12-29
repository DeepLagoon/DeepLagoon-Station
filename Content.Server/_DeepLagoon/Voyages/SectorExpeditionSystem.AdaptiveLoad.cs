using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Performance;
using Content.Server.Salvage.Expeditions;
using Content.Shared.Salvage.Expeditions;
using Content.Shared._DeepLagoon.Voyages;

namespace Content.Server._DeepLagoon.Voyages;

public sealed partial class SectorExpeditionSystem
{
    // The database releases by trip, so a retry of the same planet by the same
    // trip must wait for its outstanding release, even when the map is already gone.
    private readonly HashSet<(Guid Trip, int Planet)> _planetReleases = new();

    // A destroyed ship is removed from _trips after rescue. Keep only the identity
    // of its unlanded request while a visitor, cargo or inbound flight protects it.
    private readonly record struct LostLanding(EntityUid Ship, EntityUid Map, (string Sector, int Planet) Key,
        Guid Trip, SalvageMissionParams Request);
    private readonly LinkedList<LostLanding> _deferredLandings = new();
    private readonly Dictionary<EntityUid, LinkedListNode<LostLanding>> _deferredByMap = new();

    private void CancelQueuedPlanetPreparation(Trip trip)
    {
        if (trip.PendingGeneration != null && _salvage.CancelDeferredGeneration(trip.Ship))
            CancelNewPlanet(trip);
    }

    // A ship can disappear before a queued job starts, before it publishes a map, or in
    // hyperspace. The callback is not raised for a deleted ship. Never infer ownership
    // from a ship or planet number alone: both can be reused by subsequent flights.
    private bool CancelNewPlanet(Trip trip)
    {
        var request = trip.PendingGeneration ?? trip.FirstLanding;
        if (request == null || trip.Revisit)
            return false;

        var planet = trip.Planet;
        var key = (PlanetSessionKey(trip), planet);
        var accepted = trip.FirstLanding != null;
        if (accepted && (trip.Phase != Phase.GeneratingPlanet || !TerminatingOrDeleted(trip.Ship)))
            return false;

        if (trip.PlanetMap is { } map && !TerminatingOrDeleted(map))
        {
            var landing = new LostLanding(trip.Ship, map, key, trip.Id, request);
            if (TryRetireInitialSurface(landing, accepted, out var blocked) == null)
            {
                if (blocked)
                {
                    if (!_deferredByMap.ContainsKey(map))
                        _deferredByMap.Add(map, _deferredLandings.AddLast(landing));
                    trip.FirstLanding = null;
                }
                return false;
            }
        }
        else if (accepted)
            return false; // Preserve missing-snapshot protection after a manual deletion.

        if (!accepted)
            _planetLaunching.Remove(key);
        trip.PendingGeneration = null;
        trip.FirstLanding = null;
        if (trip.Phase == Phase.GeneratingPlanet)
            trip.Phase = Phase.Orbit;
        trip.PlanetMap = null;

        // Only send immutable identifiers to the asynchronous release. It must not
        // remove mappings or change the phase of a later flight on completion.
        if (!trip.LocalPlanet)
            _ = ReleaseQueuedPlanetLease(trip.Cycle, trip.Sector, planet, trip.Id);
        return true;
    }

    private Visit? TryRetireInitialSurface(LostLanding landing, bool accepted, out bool blocked)
    {
        blocked = false;
        var (ship, map, key, trip, request) = landing;
        if (TerminatingOrDeleted(map) || EntityManager.IsQueuedForDeletion(map) ||
            !_planetMaps.TryGetValue(key, out var current) || current != map ||
            _retainedPlanets.Contains(map) || _finishedPlanets.Contains(map) || _sleepingPlanets.ContainsKey(key) ||
            _planetCapture?.Map == map || _planetRestore?.Key == key || IsUnloadingSectorPlanet(map) ||
            !_visits.TryGetValue(map, out var visits) || visits.Count != 1 || visits[0].Trip != trip || visits[0].Ship != ship ||
            !TryComp<SalvageExpeditionComponent>(map, out var mission) || mission.Station != ship ||
            !ReferenceEquals(mission.MissionParams, request) || mission.Stage != ExpeditionStage.Added ||
            mission.ReturnLocations.Keys.Any(other => other != ship) ||
            _landingReservations.TryGetValue(map, out var reservations) && reservations.Keys.Any(other => other != ship))
            return null;

        var retirement = EntityManager.System<StagedMapDeletionSystem>();
        if (accepted)
        {
            if (!TerminatingOrDeleted(ship) || !_createdPlanets.Contains(key) || retirement.IsPending(map))
                return null;
            if (_planetLaunching.Contains(key) || retirement.IsRetirementProtected(map))
            {
                blocked = true;
                return null;
            }
        }

        // Prevent the late shutdown of this private map from settling the next mission.
        var owner = visits[0];
        mission.Station = EntityUid.Invalid;
        ForgetRetainedPlanet(map);
        retirement.QueueFrom(map, RetirementSource.SectorPlanet);
        _createdPlanets.Remove(key);
        return owner;
    }

    private void ForgetDeferredLanding(EntityUid map)
    {
        if (_deferredByMap.Remove(map, out var node))
            _deferredLandings.Remove(node);
    }

    private void RetryDeferredLanding()
    {
        // One protection scan per interval. A long-lived visitor must not starve other planets.
        if (_deferredLandings.First is not { } node)
            return;
        var owner = TryRetireInitialSurface(node.Value, true, out var blocked);
        if (blocked)
        {
            _deferredLandings.RemoveFirst();
            _deferredLandings.AddLast(node);
            return;
        }

        ForgetDeferredLanding(node.Value.Map);
        if (owner is { Local: false })
            _ = ReleaseQueuedPlanetLease(owner.Cycle, owner.Sector, owner.Planet, owner.Trip);
    }

    private async Task ReleaseQueuedPlanetLease(Guid cycle, string sector, int planet, Guid trip)
    {
        if (!_planetReleases.Add((trip, planet)))
            return;
        try
        {
            await _db.LeaseSectorPlanetAsync(cycle, sector, planet,
                SectorResearchDefinition.Count(sector, _voyages.WorldSnapshot.Seed), trip, _run, true);
        }
        catch (Exception e) { Log.Warning($"Planet lease release failed for trip {trip}, planet {planet}: {e.Message}"); }
        finally { _planetReleases.Remove((trip, planet)); }
    }
}
