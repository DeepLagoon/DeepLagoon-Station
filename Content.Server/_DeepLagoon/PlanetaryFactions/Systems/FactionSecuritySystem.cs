using System;
using System.Linq;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Server.Chat.Systems;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Content.Shared.Damage;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Storage.Components;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class FactionSecuritySystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly SharedDoorSystem _doors = default!;
    [Dependency] private readonly HqAdaptationSystem _adaptation = default!;
    [Dependency] private readonly ChatSystem _chat = default!;
    [Dependency] private readonly TagSystem _tagSystem = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<FactionPropertyComponent, StorageOpenAttemptEvent>(OnFactionStorageOpen);
        SubscribeLocalEvent<FactionPropertyComponent, EntRemovedFromContainerMessage>(OnFactionItemRemoved);
        SubscribeLocalEvent<FactionPropertyComponent, PullStartedMessage>(OnFactionPullStarted);
        SubscribeLocalEvent<FactionPropertyComponent, DamageChangedEvent>(OnFactionDamaged);
        SubscribeLocalEvent<MobStateChangedEvent>(OnMobStateChanged);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;

        UpdateRadioOperators(now);
        UpdateCheckpoints(now);
    }

    private void UpdateRadioOperators(TimeSpan now)
    {
        var q = EntityQueryEnumerator<RadioOperatorComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var radio, out var xform))
        {
            if (!radio.IsCalling)
                continue;

            if (!Exists(radio.ThreatTarget))
            {
                radio.IsCalling = false;
                radio.ThreatTarget = null;
                Dirty(uid, radio);
                continue;
            }

            if (now < radio.CallCompleteTime)
                continue;

            var hq = ResolveHeadquarters(uid, radio, xform);
            if (hq != null && Exists(radio.ThreatTarget))
            {
                RaiseLocalEvent(hq.Value, new HqReinforcementRequestedEvent(hq.Value, radio.ThreatTarget.Value, "radio-call"));
                radio.NextAllowedCallTime = now + radio.Cooldown;
            }

            radio.IsCalling = false;
            radio.ThreatTarget = null;
            Dirty(uid, radio);
        }
    }

    private void UpdateCheckpoints(TimeSpan now)
    {
        var q = EntityQueryEnumerator<CheckpointZoneComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var checkpoint, out var xform))
        {
            // Clean expired guest passes held by nearby tracked actors is handled lazily on access.
            var actors = _lookup.GetEntitiesInRange<ActorComponent>(xform.Coordinates, checkpoint.InspectionRadius);
            foreach (var actor in actors)
            {
                if (!TryComp<TransformComponent>(actor, out var actorXform))
                    continue;
                if (actorXform.MapID != xform.MapID)
                    continue;
                if (IsFactionMemberRuntime(actor.Owner, checkpoint.FactionId))
                    continue;
                if (HasValidGuestPass(actor.Owner, checkpoint.FactionId, now))
                {
                    SetCheckpointDoors(uid, checkpoint, true);
                    continue;
                }

                var violation = HasContrabandOrWeapon(actor.Owner, checkpoint);
                if (violation)
                {
                    SetCheckpointDoors(uid, checkpoint, false);
                    TryRaiseCheckpointAlert(uid, checkpoint, actor.Owner);
                    continue;
                }

                IssueGuestPass(uid, checkpoint, actor.Owner, now);
                SetCheckpointDoors(uid, checkpoint, true);
            }
        }
    }

    private void OnFactionStorageOpen(EntityUid uid, FactionPropertyComponent prop, ref StorageOpenAttemptEvent args)
    {
        if (args.Cancelled || prop.TheftReported)
            return;
        if (!IsTheftByOutsider(args.User, prop.FactionId))
            return;

        prop.TheftReported = true;
        Dirty(uid, prop);
        HandleTheftOrSabotage(uid, prop, args.User, "storage-open");
    }

    private void OnFactionItemRemoved(EntityUid uid, FactionPropertyComponent prop, EntRemovedFromContainerMessage args)
    {
        if (prop.TheftReported)
            return;

        var actor = args.Entity;
        // If actor is the removed item itself this is not theft attribution; use container owner context only when a player removes.
        // We report when a non-faction living actor is nearby and item leaves faction container.
        if (!TryFindNearbyOutsider(uid, prop.FactionId, 3f, out var outsider))
            return;
        if (outsider == EntityUid.Invalid)
            return;

        prop.TheftReported = true;
        Dirty(uid, prop);
        HandleTheftOrSabotage(uid, prop, outsider, "container-remove");
    }

    private void OnFactionPullStarted(EntityUid uid, FactionPropertyComponent prop, PullStartedMessage args)
    {
        if (prop.TheftReported)
            return;
        if (args.PulledUid != uid)
            return;
        if (!IsTheftByOutsider(args.PullerUid, prop.FactionId))
            return;

        prop.TheftReported = true;
        Dirty(uid, prop);
        HandleTheftOrSabotage(uid, prop, args.PullerUid, "pull");
    }

    private void OnFactionDamaged(EntityUid uid, FactionPropertyComponent prop, DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.Origin == null)
            return;
        if (!IsTheftByOutsider(args.Origin.Value, prop.FactionId))
            return;

        HandleTheftOrSabotage(uid, prop, args.Origin.Value, "damage", requestReinforcement: true);
        ReportDamageAdaptation(uid, prop, args);
    }

    private void OnMobStateChanged(MobStateChangedEvent ev)
    {
        if (ev.NewMobState != MobState.Dead)
            return;
        if (!TryComp<PlanetFactionComponent>(ev.Target, out var victimFaction))
            return;

        var hq = victimFaction.Headquarters;
        if (hq == null || !Exists(hq.Value))
            hq = FindFactionHeadquarters(victimFaction.FactionId);
        if (hq == null)
            return;

        // If a faction member died and there is a nearby outsider, treat as threat and report adaptation hint.
        if (TryFindNearbyOutsider(ev.Target, victimFaction.FactionId, 20f, out var outsider))
        {
            TryStartRadioCallForFaction(victimFaction.FactionId, outsider, hq.Value);
            ReportKillAdaptation(ev.Target, hq.Value, outsider);
        }
    }

    private void HandleTheftOrSabotage(EntityUid target, FactionPropertyComponent prop, EntityUid actor, string reason, bool requestReinforcement = true)
    {
        var hq = FindFactionHeadquarters(prop.FactionId);
        if (hq == null)
            return;

        if (requestReinforcement)
            TryStartRadioCallForFaction(prop.FactionId, actor, hq.Value);

        _adaptation.ReportIncident(hq.Value, ThreatCounterType.Stealth, 0.8f, $"{reason}:{ToPrettyString(target)} by {ToPrettyString(actor)}");
    }

    private void ReportDamageAdaptation(EntityUid target, FactionPropertyComponent prop, DamageChangedEvent args)
    {
        var hq = FindFactionHeadquarters(prop.FactionId);
        if (hq == null || args.Origin == null)
            return;

        var type = ThreatCounterType.LongRange;
        var amount = 0.5f;
        if (TryComp<TransformComponent>(target, out var tx) && TryComp<TransformComponent>(args.Origin.Value, out var ox) && tx.MapID == ox.MapID)
        {
            var dist = (_transform.GetWorldPosition(tx) - _transform.GetWorldPosition(ox)).Length();
            if (dist <= 4f)
            {
                type = ThreatCounterType.CloseRange;
                amount = 0.7f;
            }
            else if (dist >= 18f)
            {
                type = ThreatCounterType.LongRange;
                amount = 0.7f;
            }
        }

        // Heuristic: explosive/structural damage often indicates heavy weapons.
        var total = args.DamageDelta?.GetTotal().Float() ?? 0f;
        if (total >= 40f)
        {
            type = ThreatCounterType.HeavyArmor;
            amount = Math.Max(amount, 0.9f);
        }

        _adaptation.ReportIncident(hq.Value, type, amount, $"damage:{ToPrettyString(target)}");
    }

    private void ReportKillAdaptation(EntityUid victim, EntityUid hq, EntityUid outsider)
    {
        var type = ThreatCounterType.CloseRange;
        var amount = 1.0f;
        if (TryComp<TransformComponent>(victim, out var vx) && TryComp<TransformComponent>(outsider, out var ox) && vx.MapID == ox.MapID)
        {
            var dist = (_transform.GetWorldPosition(vx) - _transform.GetWorldPosition(ox)).Length();
            if (dist >= 18f)
                type = ThreatCounterType.LongRange;
            else if (dist <= 3f)
                type = ThreatCounterType.CloseRange;
        }

        // If outsider holds a gun, bias toward long range.
        if (HasHeldGun(outsider) && type != ThreatCounterType.LongRange)
            type = ThreatCounterType.LongRange;

        _adaptation.ReportIncident(hq, type, amount, $"kill:{ToPrettyString(victim)} by {ToPrettyString(outsider)}");
    }

    private void TryStartRadioCallForFaction(string factionId, EntityUid threat, EntityUid hq)
    {
        if (!Exists(threat))
            return;

        var now = _timing.CurTime;
        var best = EntityUid.Invalid;
        var bestDist = float.MaxValue;
        var q = EntityQueryEnumerator<RadioOperatorComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var radio, out var xform))
        {
            if (radio.IsCalling || now < radio.NextAllowedCallTime)
                continue;
            if (!IsFactionMemberRuntime(uid, factionId))
                continue;
            if (!TryComp<TransformComponent>(threat, out var threatXform) || threatXform.MapID != xform.MapID)
                continue;
            var d = (_transform.GetWorldPosition(xform) - _transform.GetWorldPosition(threatXform)).LengthSquared();
            if (d > radio.AlertRadius * radio.AlertRadius || d >= bestDist)
                continue;
            bestDist = d;
            best = uid;
        }

        if (best == EntityUid.Invalid || !TryComp<RadioOperatorComponent>(best, out var bestRadio))
            return;

        bestRadio.IsCalling = true;
        bestRadio.ThreatTarget = threat;
        bestRadio.Headquarters = hq;
        bestRadio.CallCompleteTime = now + bestRadio.CallInDuration;
        Dirty(best, bestRadio);

        _chat.TrySendInGameICMessage(best, Loc.GetString("planetary-factions-radio-alert", ("target", Name(threat))), Shared.Chat.InGameICChatType.Speak, Shared.Chat.ChatTransmitRange.Normal);
    }

    private void TryRaiseCheckpointAlert(EntityUid checkpointUid, CheckpointZoneComponent checkpoint, EntityUid intruder)
    {
        var hq = FindFactionHeadquarters(checkpoint.FactionId);
        if (hq == null)
            return;

        TryStartRadioCallForFaction(checkpoint.FactionId, intruder, hq.Value);
        _adaptation.ReportIncident(hq.Value, ThreatCounterType.Stealth, 0.4f, $"checkpoint:{ToPrettyString(checkpointUid)} intruder {ToPrettyString(intruder)}");
    }

    private void IssueGuestPass(EntityUid checkpointUid, CheckpointZoneComponent checkpoint, EntityUid user, TimeSpan now)
    {
        // Avoid duplicate passes.
        if (HasValidGuestPass(user, checkpoint.FactionId, now))
            return;

        if (checkpoint.GuestPassPrototype == default)
            return;

        if (!TryComp<TransformComponent>(user, out var xform))
            return;

        var pass = Spawn(checkpoint.GuestPassPrototype, xform.Coordinates);
        var comp = EnsureComp<GuestPassComponent>(pass);
        comp.IssuerFaction = checkpoint.FactionId;
        comp.IssuedTo = user;
        comp.ExpiresAt = now + checkpoint.GuestPassDuration;
        comp.Revoked = false;
        Dirty(pass, comp);
    }

    private bool HasValidGuestPass(EntityUid user, string factionId, TimeSpan now)
    {
        // Simple check: any guest pass component in inventory/hands/world nearby is not tracked deeply; check owned passes by scanning children is expensive.
        // Pragmatic: check if user itself has a pass entity parented in hands/nearby via metadata? Instead, look up passes globally for this user (small count).
        var q = EntityQueryEnumerator<GuestPassComponent>();
        while (q.MoveNext(out _, out var pass))
        {
            if (pass.Revoked)
                continue;
            if (pass.IssuerFaction != factionId)
                continue;
            if (pass.IssuedTo != user)
                continue;
            if (pass.ExpiresAt < now)
                continue;
            return true;
        }
        return false;
    }

    private bool HasHeldGun(EntityUid user)
    {
        if (!TryComp<HandsComponent>(user, out var hands))
            return false;
        foreach (var held in hands.Hands.Values)
        {
            if (held.HeldEntity is { } ent && HasComp<GunComponent>(ent))
                return true;
        }
        return false;
    }

    private bool HasContrabandOrWeapon(EntityUid user, CheckpointZoneComponent checkpoint)
    {
        if (!TryComp<HandsComponent>(user, out var hands))
            return false;

        foreach (var held in hands.Hands.Values)
        {
            if (held.HeldEntity is not { } heldEnt)
                continue;

            if (HasComp<GunComponent>(heldEnt))
                return true;

            // Heuristic: faction property held by outsider is contraband.
            if (TryComp<FactionPropertyComponent>(heldEnt, out var prop) && prop.FactionId == checkpoint.FactionId)
                return true;

            if (checkpoint.ContrabandTags.Count > 0 && TryComp<TagComponent>(heldEnt, out var tags))
            {
                foreach (var tag in checkpoint.ContrabandTags)
                {
                    if (_tagSystem.HasTag(tags, tag))
                        return true;
                }
            }
        }

        return false;
    }

    private bool IsFactionMemberRuntime(EntityUid uid, string factionId)
    {
        return TryComp<PlanetFactionComponent>(uid, out var faction) && faction.FactionId == factionId;
    }

    private bool IsTheftByOutsider(EntityUid actor, string factionId)
    {
        if (!HasComp<ActorComponent>(actor))
            return false;
        if (IsFactionMemberRuntime(actor, factionId))
            return false;
        return true;
    }

    private bool TryFindNearbyOutsider(EntityUid target, string factionId, float radius, out EntityUid outsider)
    {
        outsider = EntityUid.Invalid;
        if (!TryComp<TransformComponent>(target, out var xform))
            return false;

        var bestDist = float.MaxValue;
        foreach (var actor in _lookup.GetEntitiesInRange<ActorComponent>(xform.Coordinates, radius))
        {
            if (actor.Owner == target)
                continue;
            if (IsFactionMemberRuntime(actor.Owner, factionId))
                continue;
            if (!TryComp<TransformComponent>(actor.Owner, out var ax) || ax.MapID != xform.MapID)
                continue;
            var d = (_transform.GetWorldPosition(ax) - _transform.GetWorldPosition(xform)).LengthSquared();
            if (d >= bestDist)
                continue;
            bestDist = d;
            outsider = actor.Owner;
        }

        return outsider != EntityUid.Invalid;
    }

    private EntityUid? FindFactionHeadquarters(string factionId)
    {
        var q = EntityQueryEnumerator<HqCommanderComponent, PlanetFactionComponent>();
        while (q.MoveNext(out var uid, out _, out var faction))
        {
            if (faction.FactionId == factionId)
                return uid;
        }
        return null;
    }

    private EntityUid? ResolveHeadquarters(EntityUid uid, RadioOperatorComponent radio, TransformComponent xform)
    {
        if (radio.Headquarters != null && Exists(radio.Headquarters.Value))
            return radio.Headquarters.Value;

        if (TryComp<PlanetFactionComponent>(uid, out var faction))
            return FindFactionHeadquarters(faction.FactionId);

        return null;
    }

    private void SetCheckpointDoors(EntityUid checkpointUid, CheckpointZoneComponent checkpoint, bool open)
    {
        for (var i = checkpoint.ControlledDoors.Count - 1; i >= 0; i--)
        {
            var door = checkpoint.ControlledDoors[i];
            if (!Exists(door))
            {
                checkpoint.ControlledDoors.RemoveAt(i);
                continue;
            }

            if (open)
                _doors.TryOpen(door);
            else
                _doors.TryClose(door);
        }
    }
}
