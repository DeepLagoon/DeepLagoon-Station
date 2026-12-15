using System;
using System.Collections.Generic;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class PlanetDirectorSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<PlanetDirectorComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var director, out var xform))
        {
            if (now < director.NextScanTime) continue;
            director.NextScanTime = now + director.ScanInterval;
            Dirty(uid, director);
            ScanPlanet(uid, director, xform);
        }
    }

    private void ScanPlanet(EntityUid mapUid, PlanetDirectorComponent director, TransformComponent mapXform)
    {
        PruneFactions(director);
        director.KnownPlayers.Clear();
        var players = GetPlayersOnMap(mapXform.MapID);
        director.KnownPlayers.AddRange(players);

        var hasNearbyPlayers = director.IsManhuntActive
            ? players.Count > 0
            : HasAnyPlayerNearFactions(players, director, director.PlayerInterestRadius);

        UpdateTensionMatrix(mapUid, director);
        IssueStrategicOrders(director, hasNearbyPlayers);
    }

    private void PruneFactions(PlanetDirectorComponent director)
    {
        director.Factions.RemoveAll(uid => !Exists(uid) || !HasComp<HqCommanderComponent>(uid));
        if (director.Factions.Count == 0)
        {
            director.TensionMatrix.Clear();
            director.RelationMatrix.Clear();
        }
    }

    private List<EntityUid> GetPlayersOnMap(MapId mapId)
    {
        var result = new List<EntityUid>();
        var q = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.MapID == mapId)
                result.Add(uid);
        }
        return result;
    }

    private bool HasAnyPlayerNearFactions(List<EntityUid> players, PlanetDirectorComponent director, float radius)
    {
        if (players.Count == 0 || director.Factions.Count == 0) return false;
        var r2 = radius * radius;
        foreach (var factionUid in director.Factions)
        {
            if (!TryComp<TransformComponent>(factionUid, out var fx)) continue;
            var fpos = _transform.GetWorldPosition(fx);
            foreach (var player in players)
            {
                if (!TryComp<TransformComponent>(player, out var px)) continue;
                if ((_transform.GetWorldPosition(px) - fpos).LengthSquared() <= r2) return true;
            }
        }
        return false;
    }

    private void UpdateTensionMatrix(EntityUid mapUid, PlanetDirectorComponent director)
    {
        if (director.Factions.Count < 2) return;
        for (var i = 0; i < director.Factions.Count; i++)
        {
            for (var j = i + 1; j < director.Factions.Count; j++)
            {
                var a = director.Factions[i];
                var b = director.Factions[j];
                var key = MakePairKey(a, b);
                var tension = director.TensionMatrix.TryGetValue(key, out var existing) ? existing : 0f;
                tension += CalculateTensionDelta(a, b, director) * 0.25f;
                if (CalculateAverageDeficit(a, b) < 0.15f) tension = Math.Max(0f, tension - 2.5f);
                tension = Math.Clamp(tension, 0f, 100f);
                director.TensionMatrix[key] = tension;
                var oldState = director.RelationMatrix.TryGetValue(key, out var prev) ? prev : FactionRelationState.Neutral;
                var newState = ResolveRelationState(tension, director);
                director.RelationMatrix[key] = newState;
                if (oldState != newState)
                    RaiseLocalEvent(mapUid, new PlanetFactionRelationChangedEvent(a, b, oldState, newState, tension));
            }
        }
    }

    private float CalculateTensionDelta(EntityUid a, EntityUid b, PlanetDirectorComponent director)
    {
        var deficit = (CalculateFactionDeficit(a) + CalculateFactionDeficit(b)) * 0.5f;
        var delta = deficit * 18f;
        if (TryComp<TransformComponent>(a, out var xa) && TryComp<TransformComponent>(b, out var xb))
        {
            if ((_transform.GetWorldPosition(xa) - _transform.GetWorldPosition(xb)).Length() <= 220f)
                delta += 2f;
        }
        delta += director.ThreatLevel switch
        {
            >= PlanetThreatLevel.WarZone8 => 1.5f,
            >= PlanetThreatLevel.WarZone6 => 0.8f,
            >= PlanetThreatLevel.Frontier3 => 0.25f,
            _ => 0f,
        };
        return delta;
    }

    private float CalculateAverageDeficit(EntityUid a, EntityUid b) => (CalculateFactionDeficit(a) + CalculateFactionDeficit(b)) * 0.5f;

    private float CalculateFactionDeficit(EntityUid factionUid)
    {
        if (!TryComp<FactionEconomyComponent>(factionUid, out var economy) || economy.TargetStock.Count == 0) return 0f;
        float sum = 0f; var count = 0;
        foreach (var (resource, target) in economy.TargetStock)
        {
            if (target <= 0) continue;
            economy.Stock.TryGetValue(resource, out var current);
            sum += MathF.Max(0f, (target - current) / (float) target);
            count++;
        }
        return count == 0 ? 0f : Math.Clamp(sum / count, 0f, 1f);
    }

    private static FactionRelationState ResolveRelationState(float tension, PlanetDirectorComponent director)
    {
        if (tension >= director.TotalWarTensionThreshold) return FactionRelationState.TotalWar;
        if (tension >= director.WarTensionThreshold) return FactionRelationState.War;
        if (tension >= director.SkirmishTensionThreshold) return FactionRelationState.BorderSkirmish;
        if (tension >= director.SkirmishTensionThreshold * 0.5f) return FactionRelationState.Tense;
        return FactionRelationState.Neutral;
    }

    private void IssueStrategicOrders(PlanetDirectorComponent director, bool hasNearbyPlayers)
    {
        if (director.IsManhuntActive)
        {
            IssueManhuntOrders(director);
            return;
        }

        if (!hasNearbyPlayers)
        {
            foreach (var factionUid in director.Factions)
            {
                if (TryComp<HqCommanderComponent>(factionUid, out var cmd) && cmd.CurrentOrder is SquadOrderType.Assault or SquadOrderType.SearchAndDestroy)
                { cmd.CurrentOrder = SquadOrderType.Defend; cmd.CurrentObjective = factionUid; Dirty(factionUid, cmd); }
            }
            return;
        }

        foreach (var factionUid in director.Factions)
        {
            if (!TryComp<HqCommanderComponent>(factionUid, out var commander)) continue;
            var (target, relation) = PickEnemyTargetForFaction(factionUid, director);
            if (target != null && relation >= FactionRelationState.BorderSkirmish)
            {
                commander.CurrentObjective = target;
                commander.CurrentOrder = relation >= FactionRelationState.War ? SquadOrderType.SearchAndDestroy : SquadOrderType.Assault;
            }
            else
            {
                commander.CurrentObjective = factionUid;
                commander.CurrentOrder = SquadOrderType.Defend;
            }
            Dirty(factionUid, commander);
        }
    }

    private void IssueManhuntOrders(PlanetDirectorComponent director)
    {
        foreach (var factionUid in director.Factions)
        {
            if (!TryComp<HqCommanderComponent>(factionUid, out var commander)) continue;
            commander.CurrentObjective = PickNearestPlayer(factionUid, director.KnownPlayers);
            commander.CurrentOrder = SquadOrderType.SearchAndDestroy;
            Dirty(factionUid, commander);
        }
    }

    private (EntityUid? Target, FactionRelationState Relation) PickEnemyTargetForFaction(EntityUid factionUid, PlanetDirectorComponent director)
    {
        EntityUid? bestTarget = null; var bestRelation = FactionRelationState.Neutral; var bestTension = -1f;
        foreach (var other in director.Factions)
        {
            if (other == factionUid) continue;
            var key = MakePairKey(factionUid, other);
            var tension = director.TensionMatrix.TryGetValue(key, out var t) ? t : 0f;
            var relation = director.RelationMatrix.TryGetValue(key, out var r) ? r : FactionRelationState.Neutral;
            if (relation < bestRelation || (relation == bestRelation && tension <= bestTension)) continue;
            bestRelation = relation; bestTension = tension; bestTarget = other;
        }
        return (bestTarget, bestRelation);
    }

    private EntityUid? PickNearestPlayer(EntityUid factionUid, List<EntityUid> players)
    {
        if (players.Count == 0) return null;
        if (!TryComp<TransformComponent>(factionUid, out var fx)) return players[0];
        var fpos = _transform.GetWorldPosition(fx);
        EntityUid? best = null; var bestDist = float.MaxValue;
        foreach (var p in players)
        {
            if (!Exists(p) || !TryComp<TransformComponent>(p, out var px)) continue;
            var d = (_transform.GetWorldPosition(px) - fpos).LengthSquared();
            if (d >= bestDist) continue;
            bestDist = d; best = p;
        }
        return best;
    }

    private static string MakePairKey(EntityUid a, EntityUid b)
    {
        var ua = (uint) a.Id; var ub = (uint) b.Id;
        return ua <= ub ? $"{ua}|{ub}" : $"{ub}|{ua}";
    }
}
