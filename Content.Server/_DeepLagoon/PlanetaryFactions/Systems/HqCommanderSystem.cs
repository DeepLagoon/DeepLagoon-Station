using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Server.Station.Systems;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Content.Shared.Clothing.Components;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class HqCommanderSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly HqAdaptationSystem _adaptation = default!;
    [Dependency] private readonly StationSpawningSystem _stationSpawning = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HqCommanderComponent, HqReinforcementRequestedEvent>(OnReinforcementRequested);
    }

    private void OnReinforcementRequested(EntityUid uid, HqCommanderComponent comp, ref HqReinforcementRequestedEvent ev)
    {
        if (ev.Headquarters != uid) return;
        if (Exists(ev.Threat)) comp.ReinforcementRequests.Enqueue(ev.Threat);
        if (comp.CurrentOrder == SquadOrderType.Idle) comp.CurrentOrder = SquadOrderType.Defend;
        if (comp.CurrentObjective == null && Exists(ev.Threat)) comp.CurrentObjective = ev.Threat;
        Dirty(uid, comp);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<HqCommanderComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var commander, out var xform))
        {
            if (now < commander.NextDecisionTime) continue;
            commander.NextDecisionTime = now + commander.DecisionInterval;
            Dirty(uid, commander);

            commander.ActiveSquads.RemoveAll(s => !Exists(s));
            commander.OwnedVehicles.RemoveAll(v => !Exists(v));
            if (commander.CurrentObjective != null && !Exists(commander.CurrentObjective.Value))
                commander.CurrentObjective = null;

            if (commander.CurrentObjective == null)
                commander.CurrentObjective = TryDequeueValidRequest(commander);

            var decisionScore = ScoreDecision(uid, commander);
            if (decisionScore == Decision.Assault || decisionScore == Decision.Reinforce)
                TryLaunchAssault(uid, commander, xform);
            else if (decisionScore == Decision.Defend)
                EnsureDefenseSquad(uid, commander, xform);
        }
    }

    private enum Decision { Idle, Defend, Assault, Reinforce, Retreat }

    private Decision ScoreDecision(EntityUid uid, HqCommanderComponent commander)
    {
        var threatPresent = commander.CurrentObjective != null && Exists(commander.CurrentObjective.Value);
        var scoreDefend = 0.35f + commander.ReinforcementRequests.Count * 0.15f;
        var scoreAssault = threatPresent ? 0.35f : -1f;
        var scoreReinforce = threatPresent && commander.ReinforcementRequests.Count > 0 ? 0.5f : -1f;
        var scoreIdle = threatPresent ? 0.05f : 0.2f;

        if (commander.CurrentOrder is SquadOrderType.Assault or SquadOrderType.SearchAndDestroy) scoreAssault += 0.35f;
        if (commander.CurrentOrder is SquadOrderType.Defend) scoreDefend += 0.3f;
        if (commander.ActiveSquads.Count >= commander.MaxActiveSquads) { scoreAssault -= 0.5f; scoreReinforce -= 0.3f; }

        var best = Decision.Idle; var bestScore = scoreIdle;
        if (scoreDefend > bestScore) { best = Decision.Defend; bestScore = scoreDefend; }
        if (scoreAssault > bestScore) { best = Decision.Assault; bestScore = scoreAssault; }
        if (scoreReinforce > bestScore) { best = Decision.Reinforce; bestScore = scoreReinforce; }
        return best;
    }

    private void TryLaunchAssault(EntityUid hqUid, HqCommanderComponent commander, TransformComponent hqXform)
    {
        if (commander.ActiveSquads.Count >= commander.MaxActiveSquads) return;
        if (commander.CurrentObjective == null || !TryComp<TransformComponent>(commander.CurrentObjective.Value, out var objXform)) return;
        if (objXform.MapID != hqXform.MapID) return;

        var doctrine = _adaptation.GetDoctrineSuffix(hqUid);
        var leader = SpawnSquad(hqUid, commander, hqXform, doctrine);
        if (leader == null) return;
        commander.ActiveSquads.Add(leader.Value);

        if (TryComp<SquadLeaderComponent>(leader.Value, out var leaderComp))
        {
            leaderComp.Commander = hqUid;
            leaderComp.Order = commander.CurrentOrder == SquadOrderType.Idle ? SquadOrderType.Assault : commander.CurrentOrder;
            leaderComp.ObjectiveEntity = commander.CurrentObjective;
            leaderComp.LastKnownEnemyTile = _transform.GetWorldPosition(objXform).Floored();
            Dirty(leader.Value, leaderComp);
        }

        var vehicle = FindAvailableVehicle(commander);
        if (vehicle != null && TryComp<AiVehicleComponent>(vehicle.Value, out var vehicleComp))
        {
            vehicleComp.Commander = hqUid;
            vehicleComp.HomeBase = hqUid;
            vehicleComp.State = AiVehicleState.MovingToDropoff;
            vehicleComp.TargetTile = _transform.GetWorldPosition(objXform).Floored();
            vehicleComp.CurrentWaypointIndex = 0;
            vehicleComp.AssignedSquadMembers.Clear();
            if (leaderComp != null)
            {
                foreach (var m in leaderComp.Members)
                    if (Exists(m)) vehicleComp.AssignedSquadMembers.Add(m);
            }
            Dirty(vehicle.Value, vehicleComp);
        }
    }

    private void EnsureDefenseSquad(EntityUid hqUid, HqCommanderComponent commander, TransformComponent hqXform)
    {
        if (commander.ActiveSquads.Count > 0) return;
        var leader = SpawnSquad(hqUid, commander, hqXform, _adaptation.GetDoctrineSuffix(hqUid));
        if (leader == null) return;
        commander.ActiveSquads.Add(leader.Value);
        if (TryComp<SquadLeaderComponent>(leader.Value, out var lc))
        {
            lc.Commander = hqUid; lc.Order = SquadOrderType.Defend; lc.ObjectiveEntity = hqUid;
            lc.ObjectiveTile = _transform.GetWorldPosition(hqXform).Floored();
            Dirty(leader.Value, lc);
        }
    }

    private EntityUid? SpawnSquad(EntityUid hqUid, HqCommanderComponent commander, TransformComponent hqXform, string doctrineSuffix)
    {
        var leaderProto = "PlanetaryFactionSquadLeader";
        var memberProto = "PlanetaryFactionSquadMember";
        var rallyOffset = new Vector2(2f, -2f);
        if (TryComp<HqCommanderSpawnProfileComponent>(hqUid, out var profile))
        {
            leaderProto = profile.SquadLeaderPrototype;
            memberProto = profile.SquadMemberPrototype;
            rallyOffset = profile.RallyOffset;
        }

        if (!_proto.HasIndex<EntityPrototype>(leaderProto) || !_proto.HasIndex<EntityPrototype>(memberProto))
            return null;

        var hqPos = _transform.GetWorldPosition(hqXform);
        var leader = Spawn(leaderProto, new MapCoordinates(hqPos + rallyOffset, hqXform.MapID));
        EquipGear(leader);
        var leaderComp = EnsureComp<SquadLeaderComponent>(leader);
        leaderComp.Commander = hqUid;
        leaderComp.Members.Clear();
        leaderComp.Order = commander.CurrentOrder;
        CopyFaction(hqUid, leader);

        var count = Math.Max(0, _random.Next(commander.MinSquadSize, commander.MaxSquadSize + 1) - 1);
        EntityUid? prev = null;
        for (var i = 0; i < count; i++)
        {
            var proto = memberProto + doctrineSuffix;
            if (!_proto.HasIndex<EntityPrototype>(proto)) proto = memberProto;
            var member = Spawn(proto, new MapCoordinates(hqPos + rallyOffset + new Vector2(_random.NextFloat(-2f, 2f), _random.NextFloat(-2f, 2f)), hqXform.MapID));
            EquipGear(member);
            var bot = EnsureComp<SquadBotComponent>(member);
            bot.Leader = leader;
            bot.State = SquadBotState.FollowLeader;
            if (prev != null && TryComp<SquadBotComponent>(prev.Value, out var prevBot))
            {
                prevBot.BuddyUid = member; bot.BuddyUid = prev.Value; Dirty(prev.Value, prevBot);
            }
            leaderComp.Members.Add(member);
            CopyFaction(hqUid, member);
            Dirty(member, bot);
            prev = member;
        }
        Dirty(leader, leaderComp);
        return leader;
    }

    private void EquipGear(EntityUid uid)
    {
        if (!TryComp<LoadoutComponent>(uid, out var loadout) ||
            loadout.StartingGear == null ||
            loadout.StartingGear.Count == 0)
            return;

        _stationSpawning.EquipStartingGear(uid, loadout.StartingGear[0], raiseEvent: false);
    }

    private EntityUid? FindAvailableVehicle(HqCommanderComponent commander)
    {
        foreach (var v in commander.OwnedVehicles)
        {
            if (TryComp<AiVehicleComponent>(v, out var veh) && veh.State is AiVehicleState.Idle or AiVehicleState.ReturningToBase)
                return v;
        }
        return null;
    }

    private EntityUid? TryDequeueValidRequest(HqCommanderComponent commander)
    {
        while (commander.ReinforcementRequests.Count > 0)
        {
            var uid = commander.ReinforcementRequests.Dequeue();
            if (Exists(uid)) return uid;
        }
        return null;
    }

    private void CopyFaction(EntityUid source, EntityUid target)
    {
        if (!TryComp<PlanetFactionComponent>(source, out var src)) return;
        var dst = EnsureComp<PlanetFactionComponent>(target);
        dst.FactionId = src.FactionId;
        dst.Headquarters = source;
    }
}
