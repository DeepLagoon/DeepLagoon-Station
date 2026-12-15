using System;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class SquadMemberSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SquadBotComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnShutdown(EntityUid uid, SquadBotComponent comp, ComponentShutdown args)
    {
        if (comp.BuddyUid != null && TryComp<SquadBotComponent>(comp.BuddyUid.Value, out var buddy) && buddy.BuddyUid == uid)
        {
            buddy.BuddyUid = null;
            Dirty(comp.BuddyUid.Value, buddy);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<SquadBotComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var bot, out var xform))
        {
            if (now < bot.NextReportTime) continue;
            bot.NextReportTime = now + bot.ReportInterval;
            Dirty(uid, bot);

            if (bot.Leader == null || !Exists(bot.Leader.Value) || !HasComp<SquadLeaderComponent>(bot.Leader.Value))
            {
                bot.Leader = null;
                bot.AssignedTarget = null;
                bot.HoldFire = false;
                bot.State = SquadBotState.HoldPosition;
                RemCompDeferred<SquadMoveOrderComponent>(uid);
                continue;
            }

            if (bot.BuddyUid != null && (!Exists(bot.BuddyUid.Value) || !TryComp<SquadBotComponent>(bot.BuddyUid.Value, out _)))
                bot.BuddyUid = null;

            if (bot.Leader != null)
            {
                var worldPos = _transform.GetWorldPosition(xform);
                RaiseLocalEvent(new SquadBotReportEvent(bot.Leader.Value, uid, bot.State.ToString(), bot.AssignedTarget, worldPos, now));
                bot.LastReport = bot.State.ToString();
            }
        }
    }
}
