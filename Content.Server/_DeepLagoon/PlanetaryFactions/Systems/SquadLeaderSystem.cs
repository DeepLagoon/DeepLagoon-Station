using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class SquadLeaderSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SquadLeaderComponent, ComponentShutdown>(OnLeaderShutdown);
        SubscribeLocalEvent<SquadLeaderComponent, EntityTerminatingEvent>(OnLeaderTerminating);
        SubscribeLocalEvent<SquadBotReportEvent>(OnBotReport);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<SquadLeaderComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var leader, out var xform))
        {
            if (now < leader.NextUpdateTime) continue;
            leader.NextUpdateTime = now + leader.UpdateInterval;
            Dirty(uid, leader);
            TickLeader(uid, leader, xform);
        }
    }

    private void TickLeader(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent leaderXform)
    {
        PruneMembers(leaderUid, leader);
        if (leader.Members.Count == 0) return;
        if (leader.ObjectiveEntity != null && !Exists(leader.ObjectiveEntity.Value)) leader.ObjectiveEntity = null;

        var detected = DetectEnemy(leaderUid, leader, leaderXform);
        if (detected != null)
        {
            leader.ObjectiveEntity = detected;
            if (TryComp<TransformComponent>(detected.Value, out var ex))
                leader.LastKnownEnemyTile = _transform.GetWorldPosition(ex).Floored();
            leader.LastContactTime = _timing.CurTime;
        }

        switch (leader.Order)
        {
            case SquadOrderType.Ambush:
                HandleAmbush(leaderUid, leader, leaderXform, detected);
                break;
            case SquadOrderType.Assault:
            case SquadOrderType.SearchAndDestroy:
                HandleAssault(leaderUid, leader, leaderXform, detected);
                break;
            case SquadOrderType.Retreat:
                HandleRetreat(leaderUid, leader, leaderXform);
                break;
            default:
                HandleDefend(leaderUid, leader, leaderXform, detected);
                break;
        }

        EnforceCoherency(leaderUid, leader, leaderXform);
    }

    private void HandleAmbush(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent xform, EntityUid? detected)
    {
        var center = leader.AmbushCenter ?? leader.ObjectiveTile ?? _transform.GetWorldPosition(xform).Floored();
        leader.AmbushCenter = center;
        leader.AmbushArmed = true;
        if (leader.HoldFire)
        {
            AssignAmbushPositions(leader, center);
            if (detected != null && TryComp<TransformComponent>(detected.Value, out var tx))
            {
                var targetPos = _transform.GetWorldPosition(tx);
                var centerWorld = new Vector2(center.X + 0.5f, center.Y + 0.5f);
                if ((targetPos - centerWorld).Length() <= leader.AmbushTriggerRadius)
                {
                    leader.HoldFire = false;
                    leader.AmbushArmed = false;
                    foreach (var m in leader.Members)
                    {
                        if (!TryComp<SquadBotComponent>(m, out var bot)) continue;
                        bot.HoldFire = false; bot.AssignedTarget = detected; bot.State = SquadBotState.Attack; Dirty(m, bot);
                        RaiseLocalEvent(m, new SquadVolleyOrderEvent(leaderUid, detected));
                    }
                }
            }
            return;
        }
        HandleAssault(leaderUid, leader, xform, detected);
    }

    private void HandleAssault(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent xform, EntityUid? detected)
    {
        leader.HoldFire = false; leader.AmbushArmed = false;
        var target = detected ?? leader.ObjectiveEntity;
        if (target == null || !Exists(target.Value) || !TryComp<TransformComponent>(target.Value, out var tx))
        { HandleDefend(leaderUid, leader, xform, null); return; }
        var targetPos = _transform.GetWorldPosition(tx);
        var leaderPos = _transform.GetWorldPosition(xform);
        var dir = targetPos - leaderPos;
        if (dir.LengthSquared() < 0.001f) dir = new Vector2(1, 0); else dir = Vector2.Normalize(dir);
        var right = new Vector2(-dir.Y, dir.X);
        for (var i = 0; i < leader.Members.Count; i++)
        {
            var m = leader.Members[i];
            if (!TryComp<SquadBotComponent>(m, out var bot)) continue;
            bot.HoldFire = false; bot.AssignedTarget = target; if (bot.State != SquadBotState.Reloading) bot.State = SquadBotState.Attack;
            var lateral = ((i % 2 == 0) ? -1 : 1) * ((i / 2) + 1) * 1.5f;
            var desired = targetPos - dir * 3.5f + right * lateral;
            desired = ClampToCoherency(leaderPos, desired, leader.MaxCoherencyRadius);
            SetMove(m, desired.Floored(), bot);
            Dirty(m, bot);
        }
    }

    private void HandleDefend(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent xform, EntityUid? detected)
    {
        leader.HoldFire = false; leader.AmbushArmed = false;
        if (detected != null) { HandleAssault(leaderUid, leader, xform, detected); return; }
        var anchor = leader.ObjectiveTile ?? _transform.GetWorldPosition(xform).Floored();
        var center = new Vector2(anchor.X + 0.5f, anchor.Y + 0.5f);
        for (var i = 0; i < leader.Members.Count; i++)
        {
            var m = leader.Members[i];
            if (!TryComp<SquadBotComponent>(m, out var bot)) continue;
            var angle = MathF.Tau * (i / (float) Math.Max(1, leader.Members.Count));
            var pos = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * MathF.Min(4.5f, leader.MaxCoherencyRadius * 0.45f);
            bot.AssignedTarget = null; bot.HoldFire = false; if (bot.State != SquadBotState.Reloading) bot.State = SquadBotState.HoldPosition;
            SetMove(m, pos.Floored(), bot); Dirty(m, bot);
        }
    }

    private void HandleRetreat(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent xform)
    {
        Vector2i retreat = leader.ObjectiveTile ?? _transform.GetWorldPosition(xform).Floored();
        if (leader.Commander != null && TryComp<TransformComponent>(leader.Commander.Value, out var hx))
            retreat = _transform.GetWorldPosition(hx).Floored();
        foreach (var m in leader.Members)
        {
            if (!TryComp<SquadBotComponent>(m, out var bot)) continue;
            bot.State = SquadBotState.Retreating; bot.AssignedTarget = null; bot.HoldFire = false;
            SetMove(m, retreat, bot); Dirty(m, bot);
        }
    }

    private void AssignAmbushPositions(SquadLeaderComponent leader, Vector2i center)
    {
        var centerWorld = new Vector2(center.X + 0.5f, center.Y + 0.5f);
        var forward = new Vector2(0, -1);
        for (var i = 0; i < leader.Members.Count; i++)
        {
            var m = leader.Members[i]; if (!TryComp<SquadBotComponent>(m, out var bot)) continue;
            var t = leader.Members.Count <= 1 ? 0.5f : i / (float) (leader.Members.Count - 1);
            var angle = -MathF.PI / 2f + MathF.PI * t;
            var rotated = new Vector2(forward.X * MathF.Cos(angle) - forward.Y * MathF.Sin(angle), forward.X * MathF.Sin(angle) + forward.Y * MathF.Cos(angle));
            var slot = centerWorld + rotated * MathF.Max(4f, leader.AmbushTriggerRadius + 2f);
            bot.State = SquadBotState.HoldPosition; bot.HoldFire = true; bot.AssignedTarget = null;
            SetMove(m, slot.Floored(), bot); Dirty(m, bot);
        }
    }

    private void EnforceCoherency(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent leaderXform)
    {
        var leaderPos = _transform.GetWorldPosition(leaderXform);
        foreach (var m in leader.Members)
        {
            if (!TryComp<SquadBotComponent>(m, out var bot) || !TryComp<TransformComponent>(m, out var mx)) continue;
            var pos = _transform.GetWorldPosition(mx);
            var delta = pos - leaderPos;
            if (delta.Length() <= leader.MaxCoherencyRadius) continue;
            bot.State = SquadBotState.FollowLeader; bot.AssignedTarget = null; bot.HoldFire = false;
            var pull = leaderPos + (delta.LengthSquared() < 0.001f ? new Vector2(1,0) : Vector2.Normalize(delta)) * MathF.Max(1f, leader.MaxCoherencyRadius - 2f);
            SetMove(m, pull.Floored(), bot); Dirty(m, bot);
        }
    }

    private EntityUid? DetectEnemy(EntityUid leaderUid, SquadLeaderComponent leader, TransformComponent xform)
    {
        var leaderPos = _transform.GetWorldPosition(xform);
        var scan = 18f; EntityUid? best = null; var bestDist = float.MaxValue;
        var q = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out _, out var tx))
        {
            if (tx.MapID != xform.MapID) continue;
            if (TryComp<PlanetFactionComponent>(uid, out var pf) && TryComp<PlanetFactionComponent>(leaderUid, out var lf) && pf.FactionId == lf.FactionId) continue;
            var d = (_transform.GetWorldPosition(tx) - leaderPos).LengthSquared();
            if (d > scan * scan || d >= bestDist) continue;
            bestDist = d; best = uid;
        }
        return best;
    }

    private void SetMove(EntityUid uid, Vector2i tile, SquadBotComponent bot)
    {
        bot.LastReport = $"move:{tile.X},{tile.Y}";
        var comp = EnsureComp<SquadMoveOrderComponent>(uid);
        comp.TargetTile = tile;
    }

    private void PruneMembers(EntityUid leaderUid, SquadLeaderComponent leader)
    {
        for (var i = leader.Members.Count - 1; i >= 0; i--)
        {
            var m = leader.Members[i];
            if (!Exists(m) || !TryComp<SquadBotComponent>(m, out var bot)) { leader.Members.RemoveAt(i); continue; }
            bot.Leader = leaderUid;
        }
    }

    private void OnLeaderShutdown(EntityUid uid, SquadLeaderComponent comp, ComponentShutdown args) => TryPromoteSuccessor(uid, comp);
    private void OnLeaderTerminating(EntityUid uid, SquadLeaderComponent comp, ref EntityTerminatingEvent args) => TryPromoteSuccessor(uid, comp);

    private void TryPromoteSuccessor(EntityUid leaderUid, SquadLeaderComponent leader)
    {
        if (!leader.AllowSuccession) return;
        EntityUid? successor = null;
        foreach (var m in leader.Members)
        {
            if (!Exists(m) || m == leaderUid || !HasComp<SquadBotComponent>(m)) continue;
            if (successor == null || m.Id < successor.Value.Id) successor = m;
        }
        if (successor == null) return;

        var nl = EnsureComp<SquadLeaderComponent>(successor.Value);
        nl.Commander = leader.Commander; nl.Order = leader.Order; nl.ObjectiveEntity = leader.ObjectiveEntity; nl.ObjectiveTile = leader.ObjectiveTile;
        nl.MaxCoherencyRadius = leader.MaxCoherencyRadius; nl.HoldFire = leader.HoldFire; nl.AmbushArmed = leader.AmbushArmed;
        nl.AmbushCenter = leader.AmbushCenter; nl.AmbushTriggerRadius = leader.AmbushTriggerRadius; nl.LastKnownEnemyTile = leader.LastKnownEnemyTile;
        nl.LastContactTime = leader.LastContactTime; nl.AllowSuccession = leader.AllowSuccession; nl.Members.Clear();
        foreach (var m in leader.Members)
        {
            if (!Exists(m) || m == successor.Value || !TryComp<SquadBotComponent>(m, out var bot)) continue;
            bot.Leader = successor.Value; nl.Members.Add(m); Dirty(m, bot);
        }
        RemComp<SquadBotComponent>(successor.Value);
        Dirty(successor.Value, nl);
    }

    private void OnBotReport(ref SquadBotReportEvent ev)
    {
        if (!TryComp<SquadLeaderComponent>(ev.Leader, out var leader)) return;
        if (ev.Target != null && Exists(ev.Target.Value))
        {
            leader.LastKnownEnemyTile = ev.WorldPosition?.Floored() ?? leader.LastKnownEnemyTile;
            if (leader.ObjectiveEntity == null) leader.ObjectiveEntity = ev.Target.Value;
        }
    }

    private static Vector2 ClampToCoherency(Vector2 leaderPos, Vector2 desired, float maxRadius)
    {
        var delta = desired - leaderPos;
        var dist = delta.Length();
        if (dist <= maxRadius || dist <= 0.001f) return dist <= 0.001f ? leaderPos : desired;
        return leaderPos + delta / dist * maxRadius;
    }
}
