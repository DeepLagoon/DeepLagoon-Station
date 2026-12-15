using System;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Server.Chat.Systems;
using Content.Server.Radio.EntitySystems;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Content.Shared.Chat;
using Content.Shared.Prototypes;
using Content.Shared.Radio;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

/// <summary>
/// Periodic and event-driven faction radio chatter. Uses the shared
/// factionChatterProfile prototype as a phrase book and only speaks when
/// somebody is close enough to hear it.
/// </summary>
public sealed class FactionChatterSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly ChatSystem _chat = default!;
    [Dependency] private readonly RadioSystem _radio = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FactionChatterComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<SquadVolleyOrderEvent>(OnVolley);
        SubscribeLocalEvent<HqReinforcementRequestedEvent>(OnReinforcementRequested);
    }

    private void OnMapInit(EntityUid uid, FactionChatterComponent comp, MapInitEvent args)
    {
        comp.NextChatterTime = _timing.CurTime + NextDelay(comp);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;

        var q = EntityQueryEnumerator<FactionChatterComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var chatter, out var xform))
        {
            if (now < chatter.NextChatterTime)
                continue;
            chatter.NextChatterTime = now + NextDelay(chatter);
            Dirty(uid, chatter);

            var partner = FindNearbyPlayer(xform, chatter.SpeakRange);
            if (partner == null)
                continue;

            chatter.ConversationPartner = partner;
            var profile = GetProfile(chatter);
            var lines = profile?.PatrolLines;
            if (lines == null || lines.Count == 0)
            {
                if (chatter.FallbackLines.Count == 0)
                    continue;
                Say(uid, chatter, Loc.GetString(_random.Pick(chatter.FallbackLines)), false);
                continue;
            }

            Say(uid, chatter, Loc.GetString(_random.Pick(lines), ("name", Name(partner.Value))), false);
        }
    }

    private void OnVolley(ref SquadVolleyOrderEvent ev)
    {
        if (!TryGetChatter(ev.Leader, out var uid, out var chatter))
            return;

        var profile = GetProfile(chatter);
        var lines = profile?.CombatLines;
        if (lines == null || lines.Count == 0)
            return;

        Say(uid, chatter, Loc.GetString(_random.Pick(lines)), true);
    }

    private void OnReinforcementRequested(ref HqReinforcementRequestedEvent ev)
    {
        if (!TryComp<FactionChatterComponent>(ev.Headquarters, out var chatter))
            return;

        var profile = GetProfile(chatter);
        var lines = profile?.RadioReports;
        if (lines == null || lines.Count == 0)
            lines = profile?.AlertLines;
        if (lines == null || lines.Count == 0)
            return;

        Say(ev.Headquarters, chatter, Loc.GetString(_random.Pick(lines), ("target", Name(ev.Threat))), true);
    }

    private FactionChatterProfilePrototype? GetProfile(FactionChatterComponent chatter)
    {
        return _proto.TryIndex<FactionChatterProfilePrototype>(chatter.ChatterProfile, out var profile)
            ? profile
            : null;
    }

    private bool TryGetChatter(EntityUid uid, out EntityUid chatterUid, out FactionChatterComponent chatter)
    {
        chatterUid = default;
        chatter = default!;

        if (TryComp<FactionChatterComponent>(uid, out var direct))
        {
            chatterUid = uid;
            chatter = direct;
            return true;
        }

        if (!TryComp<PlanetFactionComponent>(uid, out var faction))
            return false;
        if (faction.Headquarters == null || !TryComp<FactionChatterComponent>(faction.Headquarters.Value, out var hqChatter))
            return false;

        chatterUid = faction.Headquarters.Value;
        chatter = hqChatter;
        return true;
    }

    private EntityUid? FindNearbyPlayer(TransformComponent xform, float radius)
    {
        var origin = _transform.GetWorldPosition(xform);
        var r2 = radius * radius;
        var q = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out _, out var px))
        {
            if (px.MapID != xform.MapID)
                continue;
            if ((_transform.GetWorldPosition(px) - origin).LengthSquared() > r2)
                continue;
            return uid;
        }

        return null;
    }

    private void Say(EntityUid uid, FactionChatterComponent chatter, string message, bool radio)
    {
        _chat.TrySendInGameICMessage(
            uid,
            message,
            InGameICChatType.Speak,
            ChatTransmitRange.Normal,
            checkRadioPrefix: false,
            ignoreActionBlocker: true);

        if (!radio || !chatter.CanUseFactionRadio)
            return;
        if (!_proto.HasIndex<RadioChannelPrototype>(chatter.RadioChannel))
            return;

        _radio.SendRadioMessage(uid, message, chatter.RadioChannel, uid);
    }

    private TimeSpan NextDelay(FactionChatterComponent comp)
    {
        var min = (float) comp.MinCooldown.TotalSeconds;
        var max = (float) comp.MaxCooldown.TotalSeconds;
        if (max < min)
            max = min;
        return TimeSpan.FromSeconds(_random.NextFloat(min, max + 0.01f));
    }
}
