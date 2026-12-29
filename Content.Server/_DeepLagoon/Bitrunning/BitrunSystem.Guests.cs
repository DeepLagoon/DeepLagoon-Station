using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Server.Ghost.Roles.Events;
using Content.Shared.Follower;
using Content.Shared.Follower.Components;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Content.Shared._DeepLagoon.Bitrunning;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Systems;
using Content.Server.NPC.HTN;
using Content.Shared.Clothing.Components;
using Content.Shared.Ghost.Roles.Components;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Server.Mind;
using Content.Shared.Ghost;
using Robust.Shared.Network;

namespace Content.Server._DeepLagoon.Bitrunning;

[RegisterComponent]
public sealed partial class BitrunDomainGuestComponent : Component
{
    [DataField] public bool Islander;
    [DataField] public bool Antagonist;
    [DataField] public bool DeathCounted;
}

[RegisterComponent]
public sealed partial class BitrunTemporaryRoleComponent : Component
{
    [DataField] public EntityUid PreviousMind;
    [DataField] public EntityUid? TemporaryMind;
    [DataField] public NetUserId User;
}

public sealed partial class BitrunSystem
{
    [Dependency] private NpcFactionSystem _npcFactions = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private FollowerSystem _followers = default!;

    private void InitializeGuests()
    {
        SubscribeLocalEvent<BitrunDomainGuestComponent, GhostRoleSpawnerUsedEvent>(OnDomainGuestClaimed);
        SubscribeLocalEvent<BitrunDomainGuestComponent, MobStateChangedEvent>(OnDomainGuestState);
        SubscribeLocalEvent<BitrunDomainGuestComponent, MapInitEvent>(OnDomainGuestInit);
        SubscribeLocalEvent<BitrunDomainGuestComponent, GhostRoleMindTransferEvent>(CaptureGuestMind);
        SubscribeLocalEvent<BitrunGlitchComponent, GhostRoleMindTransferEvent>(CaptureGlitchMind);
        SubscribeLocalEvent<BitrunTemporaryRoleComponent, MindAddedMessage>(OnTemporaryMindAdded);
        SubscribeLocalEvent<BitrunTemporaryRoleComponent, EntityTerminatingEvent>(OnTemporaryRoleTerminating, before: [typeof(MindSystem)]);
        SubscribeLocalEvent<BitrunTemporaryRoleComponent, MobStateChangedEvent>(OnTemporaryRoleDeath);
    }

    private void CaptureGuestMind(EntityUid uid, BitrunDomainGuestComponent component, GhostRoleMindTransferEvent args) => CaptureTemporaryMind(uid, args);
    private void CaptureGlitchMind(EntityUid uid, BitrunGlitchComponent component, GhostRoleMindTransferEvent args) => CaptureTemporaryMind(uid, args);

    private void CaptureTemporaryMind(EntityUid uid, GhostRoleMindTransferEvent args)
    {
        if (!_mind.TryGetMind(args.Player.UserId, out var previous, out _))
            return;
        var temporary = EnsureComp<BitrunTemporaryRoleComponent>(uid);
        temporary.PreviousMind = previous.Value;
        temporary.User = args.Player.UserId;
    }

    private void OnTemporaryMindAdded(EntityUid uid, BitrunTemporaryRoleComponent component, MindAddedMessage args)
    {
        // Only the fresh ghost-role mind belongs to the domain. Never capture a later takeover.
        if (args.Mind.Comp.UserId == component.User && args.Mind.Comp.OriginalOwnedEntity == GetNetEntity(uid))
            component.TemporaryMind ??= args.Mind.Owner;
    }

    private void OnTemporaryRoleTerminating(Entity<BitrunTemporaryRoleComponent> ent, ref EntityTerminatingEvent args) => RestoreTemporaryMind(ent);

    private void OnTemporaryRoleDeath(Entity<BitrunTemporaryRoleComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Dead)
            RestoreTemporaryMind(ent);
    }

    private void RestoreTemporaryMind(Entity<BitrunTemporaryRoleComponent> ent, EntityCoordinates? origin = null)
    {
        if (ent.Comp.TemporaryMind is not { } temporary || temporary == ent.Comp.PreviousMind ||
            !_mind.TryGetMind(ent.Comp.User, out var current, out var role) || current != temporary ||
            role.OriginalOwnedEntity != GetNetEntity(ent.Owner) ||
            role.OwnedEntity != ent.Owner && !OrdinaryObserver(role.OwnedEntity) ||
            role.VisitingEntity is { } visit && !OrdinaryObserver(visit) ||
            !TryComp<MindComponent>(ent.Comp.PreviousMind, out var previous) || previous.UserId != null ||
            HasComp<ActorComponent>(previous.CurrentEntity))
            return;

        ent.Comp.TemporaryMind = null;
        _mind.SetUserId(ent.Comp.PreviousMind, ent.Comp.User, previous);
        // SetUserId detaches the player but leaves the old mind on its body. Even a detached
        // mind protects LastMob and OriginalOwnedEntity from staged deletion. These roles and
        // their temporary mind were spawned in nullspace and do not leave with the map.
        _mind.TransferTo(temporary, null, ghostCheckOverride: true, createGhost: false, mind: role);
        foreach (var id in role.MindRoles)
        {
            if (TryComp<MindRoleComponent>(id, out var marker) && marker.Mind.Owner == temporary)
                QueueDel(id);
        }
        QueueDel(temporary);

        if (previous.CurrentEntity is not { } body || TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body))
            _ghosts.SpawnGhost((ent.Comp.PreviousMind, previous), origin, canReturn: false);
        else if (!HasComp<GhostComponent>(body) && _mobState.IsDead(body))
            _ghosts.OnGhostAttempt(ent.Comp.PreviousMind, true, mind: previous);
    }

    private void ReleaseDomainGuests(Run run)
    {
        // The retiring map is paused. Waiting for death or entity termination would deadlock
        // with retirement's player protection. Only release the roles of this finished run.
        var origin = TryComp<TransformComponent>(run.Server, out var server) && CanReturnTo(server.Coordinates)
            ? server.Coordinates
            : (EntityCoordinates?) null;
        foreach (var guest in FindMapEntities<BitrunTemporaryRoleComponent>(run.Map))
        {
            if (TryComp<BitrunVirtualEntityComponent>(guest, out var simulated) && simulated.Domain == run.Map &&
                TryComp<BitrunTemporaryRoleComponent>(guest, out var role))
                RestoreTemporaryMind((guest, role), origin);
        }

        // Move the existing observer, preserving its mind, role and ability to return to a body.
        foreach (var uid in FindMapEntities<GhostComponent>(run.Map))
        {
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                !OrdinaryObserver(uid) ||
                !TryComp<ActorComponent>(uid, out var actor) || _admins.IsAdmin(actor.PlayerSession, includeDeAdmin: true) ||
                !_mind.TryGetMind(actor.PlayerSession.UserId, out _, out var mind) || mind.CurrentEntity != uid)
                continue;

            origin ??= _ticker.GetObserverSpawnPoint();
            if (!CanReturnTo(origin.Value))
                break;
            if (TryComp<FollowerComponent>(uid, out var follower))
                _followers.StopFollowingEntity(uid, follower.Following, deparent: false);
            _transform.SetCoordinates(uid, origin.Value);
            _transform.AttachToGridOrMap(uid);
        }
    }

    private bool OrdinaryObserver(EntityUid? uid) =>
        uid is { } entity && TryComp<GhostComponent>(entity, out var ghost) &&
        !ghost.AdminMovement && !ghost.CanGhostInteract &&
        MetaData(entity).EntityPrototype?.ID == GameTicker.ObserverPrototypeName;

    private bool CanReturnTo(EntityCoordinates coordinates) =>
        coordinates.IsValid(EntityManager) && !TerminatingOrDeleted(coordinates.EntityId) &&
        coordinates.GetMapUid(EntityManager) is { } map && !TerminatingOrDeleted(map) &&
        !_maps.IsPaused(map) && !_domains.ContainsKey(map) && !_retirement.IsPendingAt(coordinates);

    private void OnDomainGuestInit(Entity<BitrunDomainGuestComponent> guest, ref MapInitEvent args)
    {
        if (guest.Comp.Antagonist)
            MakeDomainNpcFriendly(guest);
    }

    // WhiteMoon's npc_friendly adds the hostile wildlife factions to domain
    // actors. Keep the actors friendly to each faction without changing NPC AI
    // or the faction membership of bitrunners.
    private void MakeDomainNpcFriendly(EntityUid actor)
    {
        _npcFactions.ClearFactions(actor);
        foreach (var faction in new[] { "SimpleHostile", "Syndicate", "SyndicateNF", "PirateNF", "Xeno", "Dragon", "Zombie", "BitrunHeretic" })
            _npcFactions.AddFaction(actor, faction);
        if (Transform(actor).MapUid is { } map)
        {
            foreach (var npc in FindMapEntities<HTNComponent>(map))
                _npcFactions.IgnoreEntity(npc, actor);
        }
    }

    private ProtoId<StartingGearPrototype>? DefenderGear(Run run)
    {
        var choices = new List<ProtoId<StartingGearPrototype>>();
        foreach (var spawner in FindMapEntities<GhostRoleMobSpawnerComponent>(run.Map))
        {
            if (Comp<GhostRoleMobSpawnerComponent>(spawner).Prototype is not { } body)
                continue;
            var prototype = _prototypes.Index(body);
            if (!prototype.TryGetComponent<BitrunDomainGuestComponent>(out var guest) || !guest.Antagonist ||
                !prototype.TryGetComponent<LoadoutComponent>(out var loadout) || loadout.StartingGear == null)
                continue;
            choices.AddRange(loadout.StartingGear);
        }
        if (choices.Count == 0)
            return null;
        return _random.Pick(choices);
    }

    private void OnDomainGuestClaimed(Entity<BitrunDomainGuestComponent> guest, ref GhostRoleSpawnerUsedEvent args)
    {
        if (Transform(guest).MapUid is not { } map || !_domains.TryGetValue(map, out var run) || run.Completed)
        {
            QueueDel(guest);
            return;
        }
        EnsureComp<BitrunVirtualEntityComponent>(guest).Domain = map;
        run.Threats.Add(guest);
        _popup.PopupEntity(Loc.GetString("bitrun-guest-domain-bound"), guest, guest);
    }

    private void OnDomainGuestState(Entity<BitrunDomainGuestComponent> guest, ref MobStateChangedEvent args)
    {
        if (!guest.Comp.Islander || guest.Comp.DeathCounted || args.NewMobState != MobState.Dead ||
            Transform(guest).MapUid is not { } map || !_domains.TryGetValue(map, out var run) ||
            run.Domain.Objective != BitrunObjective.Island)
            return;
        guest.Comp.DeathCounted = true;
        AdvanceObjective(run, 1, Transform(guest).Coordinates);
    }
}
