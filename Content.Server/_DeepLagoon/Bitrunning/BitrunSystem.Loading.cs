using System.IO;
using System.Linq;
using Content.Server._DeepLagoon.Mapping;
using Content.Server._DeepLagoon.Performance;
using Content.Shared._DeepLagoon.Bitrunning;
using Content.Shared._DeepLagoon.Mapping;
using Content.Shared.Mind.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using BitrunLoadClock = System.Diagnostics.Stopwatch;

namespace Content.Server._DeepLagoon.Bitrunning;

public sealed partial class BitrunSystem
{
    private static readonly TimeSpan DomainLoadBudget = TimeSpan.FromMilliseconds(3);
    private readonly Dictionary<EntityUid, DomainLoad> _runLoads = new();
    private readonly Queue<EntityUid> _runLoadOrder = new();
    private readonly Queue<(EntityUid Map, IEnumerator<EntityUid> Entities)> _runLoadGarbage = new();

    private sealed class DomainLoad(Lobby lobby, EntityUid map, MapId mapId, MapLoaderSystem.IncrementalGridLoad load)
    {
        public readonly Lobby Lobby = lobby;
        public readonly EntityUid Map = map;
        public readonly MapId MapId = mapId;
        public readonly MapLoaderSystem.IncrementalGridLoad Load = load;
        public IEnumerator<bool> Steps = default!;
        public Run? Run;
        public readonly long Started = BitrunLoadClock.GetTimestamp();
        public double MaximumStepMs;
    }

    private bool BeginRunLoad(EntityUid server, BitrunServerComponent machine, BitrunDomainPrototype domain,
        EntityUid receiver, bool random, Guid session)
    {
        if (!CanScheduleRun(server, machine, domain, receiver) || _runLoads.ContainsKey(server)
            || !_lobbies.TryGetValue(server, out var lobby) || lobby.Id != session)
            return false;

        var map = _maps.CreateMap(out var mapId, runMapInit: false);
        try
        {
            _maps.SetPaused(mapId, true);
            _maps.SetAmbientLight(mapId, Color.Black);
            var load = _loader.BeginIncrementalGridLoad(mapId, domain.Map, allowPostMapInit: true);
            var work = new DomainLoad(lobby, map, mapId, load);
            work.Steps = PrepareDomain(work).GetEnumerator();
            _runLoads.Add(server, work);
            _runLoadOrder.Enqueue(server);
            _results[server] = Loc.GetString("bitrun-preparing");
            return true;
        }
        catch (Exception error)
        {
            _retirement.QueueFrom(map, RetirementSource.Bitrunning);
            Log.Error($"Could not prepare bitrun domain {domain.ID}: {error}");
            return false;
        }
    }

    private IEnumerable<bool> PrepareDomain(DomainLoad work)
    {
        while (work.Load.MoveNext())
            yield return true;
        if (work.Load.Grid is not { } grid)
            throw new InvalidDataException($"Could not load bitrun domain {work.Lobby.Domain.ID}.");
        GridMapSourceExtensions.Record(grid.Owner, work.Lobby.Domain.Map);
        yield return true;

        var environment = EnsureComp<GridEnvironmentComponent>(grid.Owner);
        environment.SafeAtmosphere = true;
        _environment.RefreshGrid(grid.Owner, environment);
        yield return true;

        var lobby = work.Lobby;
        var run = work.Run = new Run(lobby.Id, lobby.Server, lobby.Receiver, work.Map, work.MapId,
            lobby.Domain, _timing.CurTime, lobby.Random);
        // Tag late map-init spawns too while the domain is still private and paused.
        _domains.Add(work.Map, run);
        run.Spawns.AddRange(FindMapEntities<BitrunAvatarSpawnComponent>(work.Map));
        run.Goals.AddRange(FindMapEntities<BitrunCacheGoalComponent>(work.Map));
        run.CacheSpawns.AddRange(FindMapEntities<BitrunCacheSpawnComponent>(work.Map));
        if (run.Spawns.Count == 0 || run.Goals.Count == 0 || run.CacheSpawns.Count == 0
            || FindMapEntities<BitrunExitComponent>(work.Map).Count == 0)
            throw new InvalidDataException($"Bitrun domain {lobby.Domain.ID} lacks a spawn, cache, goal or exit marker.");
        yield return true;

        (run.AttackerSpawns, run.DefenderSpawns) = FindTeamSpawns(grid, run.Spawns, run.CacheSpawns);
        if (run.AttackerSpawns.Count == 0 || run.DefenderSpawns.Count == 0)
            throw new InvalidDataException($"Bitrun domain {lobby.Domain.ID} lacks safe starting positions for both sides.");
        yield return true;

        ConfigureObjectives(run);
        if (lobby.Domain.Objective == BitrunObjective.Boss && run.Targets.Count == 0)
            throw new InvalidDataException($"Bitrun boss domain {lobby.Domain.ID} has no megafauna at its boss marker.");
        if (lobby.Domain.Objective == BitrunObjective.Cache)
            SpawnCache(run);
        yield return true;

        // Traverse this map instead of scanning every entity in the live round.
        var pending = new Stack<EntityUid>();
        var seen = new HashSet<EntityUid>();
        pending.Push(work.Map);
        while (pending.TryPop(out var entity))
        {
            if (!seen.Add(entity) || TerminatingOrDeleted(entity) || !TryComp<TransformComponent>(entity, out var transform))
                continue;
            // Admin visitors can enter between loading ticks. Their real bodies
            // and inventories are not part of the simulated domain.
            if (!HasComp<BitrunVirtualEntityComponent>(entity)
                && (HasComp<ActorComponent>(entity) || TryComp<MindContainerComponent>(entity, out var mind) && mind.HasMind)
                && !work.Load.Entities.Contains(entity))
                continue;
            var children = transform.ChildEnumerator;
            while (children.MoveNext(out var child))
                pending.Push(child);
            if (entity != work.Map && entity != grid.Owner && transform.MapUid == work.Map)
                EnsureComp<BitrunVirtualEntityComponent>(entity).Domain = work.Map;
            yield return true;
        }
    }

    private void UpdateRunLoads()
    {
        if (_runLoads.Count == 0 && _runLoadGarbage.Count == 0)
            return;
        var started = BitrunLoadClock.GetTimestamp();
        var steps = 0;
        while (_runLoadGarbage.TryPeek(out var garbage) && steps++ < 64 && BitrunLoadClock.GetElapsedTime(started) < DomainLoadBudget)
        {
            if (!garbage.Entities.MoveNext())
            {
                garbage.Entities.Dispose();
                _runLoadGarbage.Dequeue();
                continue;
            }
            var entity = garbage.Entities.Current;
            // The staged map remover owns attached entities. Allocations cancelled
            // before hierarchy setup may still be in nullspace and need separate cleanup.
            if (!TerminatingOrDeleted(entity) && (!TryComp<TransformComponent>(entity, out var transform) || transform.MapUid != garbage.Map))
                QueueDel(entity);
        }

        var waiting = _runLoadOrder.Count;
        while (waiting-- > 0 && _runLoadOrder.Count > 0 && steps < 512 && BitrunLoadClock.GetElapsedTime(started) < DomainLoadBudget)
        {
            var server = _runLoadOrder.Dequeue();
            if (!_runLoads.TryGetValue(server, out var work))
                continue;
            try
            {
                if (!_lobbies.TryGetValue(server, out var lobby) || lobby != work.Lobby
                    || !TryComp<BitrunServerComponent>(server, out var machine)
                    || !CanScheduleRun(server, machine, lobby.Domain, lobby.Receiver))
                    throw new InvalidOperationException("Bitrun equipment changed while preparing the domain.");

                var complete = false;
                for (var batch = 0; batch < 512 && steps++ < 512 && BitrunLoadClock.GetElapsedTime(started) < DomainLoadBudget; batch++)
                {
                    var stepAt = BitrunLoadClock.GetTimestamp();
                    var more = work.Steps.MoveNext();
                    work.MaximumStepMs = Math.Max(work.MaximumStepMs, BitrunLoadClock.GetElapsedTime(stepAt).TotalMilliseconds);
                    if (!more) { complete = true; break; }
                    if (!work.Load.Completed && work.Load.Phase == GridLoadPhase.Read)
                        break;
                }
                if (!complete) { _runLoadOrder.Enqueue(server); continue; }
                if (work.Run is not { } run)
                    throw new InvalidDataException("Bitrun domain preparation produced no run.");
                _runLoads.Remove(server);
                if (_runLoads.Count == 0) _runLoadOrder.Clear();
                work.Steps.Dispose(); work.Load.Dispose();
                run.Started = _timing.CurTime;
                run.EndsAt = run.Started + RunDuration;
                _runs.Add(server, run);
                _results.Remove(server);
                _latestRuns[server] = run.Id;
                _maps.SetPaused(run.MapId, false);
                _appearance.SetData(server, BitrunMachineVisuals.Active, true);
                CompleteLobbyLaunch(lobby, machine, run);
                if (_runs.ContainsKey(server))
                    Log.Info($"Bitrun {run.Id} launched {run.Domain.ID} from {server} for R&D {run.Receiver}: " +
                        $"load_wall_ms={BitrunLoadClock.GetElapsedTime(work.Started).TotalMilliseconds:F1} max_step_ms={work.MaximumStepMs:F2} " +
                        $"loader_max_ms={work.Load.MaximumStepMilliseconds:F2} loader_phase={work.Load.MaximumStepPhase}");
            }
            catch (Exception error)
            {
                if (work.Run is { } run && _runs.TryGetValue(server, out var published) && published == run)
                    Finish(run);
                CancelRunLoad(server, work);
                CancelLobby(work.Lobby);
                if (!TerminatingOrDeleted(server)) _results[server] = Loc.GetString("bitrun-start-failed");
                Log.Error($"Could not load bitrun domain {work.Lobby.Domain.ID}: {error}");
            }
        }
    }

    private void CancelRunLoad(EntityUid server, DomainLoad? detached = null)
    {
        if (!_runLoads.Remove(server, out var work)) work = detached;
        if (work == null) return;
        _results.Remove(server);
        if (_runLoads.Count == 0) _runLoadOrder.Clear();
        work.Steps.Dispose(); work.Load.Dispose();
        _domains.Remove(work.Map);
        _runLoadGarbage.Enqueue((work.Map, work.Load.Entities.GetEnumerator()));
        _retirement.QueueFrom(work.Map, RetirementSource.Bitrunning);
    }

    public override void Shutdown()
    {
        foreach (var server in _runLoads.Keys.ToArray()) CancelRunLoad(server);
        foreach (var garbage in _runLoadGarbage) garbage.Entities.Dispose();
        _runLoadGarbage.Clear(); _runLoadOrder.Clear();
        base.Shutdown();
    }
}
