using System.Numerics;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._Mono.Radar;
using Content.Server.Shuttles.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Shuttles.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.Projectiles.TargetSeeking;

public sealed partial class TargetSeekingSystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private GunSystem _guns = default!;

    private List<Entity<MapGridComponent>> _hostileGridCandidates = new();
    private readonly Dictionary<EntityUid, EntityUid> _radarTargets = new();

    public EntityUid? GetPriorityShuttleTarget(EntityUid shooter, NetEntity? candidate, MapCoordinates origin,
        MapCoordinates cursor, float radarRange)
    {
        const float cursorMargin = 16f;
        if (TryGetEntity(candidate, out var selected) && IsRadarTarget(selected.Value))
            return selected;

        // A direct click on the hull also works when a contact label is unavailable.
        if (_maps.TryFindGridAt(cursor, out var underCursor, out _) && IsRadarTarget(underCursor))
            return underCursor;

        return null;

        bool IsRadarTarget(EntityUid target)
        {
            if (!TryGetHostileShuttle(target, shooter, origin.MapId, out var grid, out var body) ||
                (TryComp<IFFComponent>(target, out var iff) && (iff.Flags & IFFFlags.HideLabel) != 0))
                return false;

            var xform = Transform(target);
            var center = GetShuttleCenter(xform, body);
            return Vector2.DistanceSquared(origin.Position, center) <= radarRange * radarRange &&
                   grid.LocalAABB.Enlarged(cursorMargin).Contains(Vector2.Transform(cursor.Position, _transform.GetInvWorldMatrix(xform)));
        }
    }

    public void FireAtPriorityShuttle(EntityUid shooter, Entity<GunComponent> gun, EntityCoordinates aim, EntityUid shuttle)
    {
        _radarTargets.Add(gun, shuttle);
        try
        {
            _guns.AttemptShoot(shooter, gun, gun.Comp, aim);
        }
        finally
        {
            _radarTargets.Remove(gun);
        }
    }

    private void OnDesignatedRadarShot(Entity<MechEquipmentComponent> gun, ref GunShotEvent args)
    {
        if (!_radarTargets.Remove(gun, out var shuttle))
            return;

        foreach (var (projectile, _) in args.Ammo)
        {
            if (projectile is not { } uid || !TryComp<TargetSeekingComponent>(uid, out var guidance) ||
                !guidance.HostileShuttlesOnly || !TryGetHostileShuttle(shuttle, args.User, Transform(uid).MapID, out _, out _))
                continue;

            SetSeekerTarget((uid, guidance), shuttle);
        }
    }

    private void AcquireHostileShuttle(EntityUid uid, TargetSeekingComponent component, TransformComponent xform)
    {
        var source = _transform.GetMapCoordinates(uid, xform);
        var shooter = GetShooter(uid);
        var range = new Vector2(component.DetectionRange);
        var velocity = _physics.GetMapLinearVelocity(uid, xform: xform);
        var forward = velocity.LengthSquared() > 0.01f
            ? Vector2.Normalize(velocity)
            : _transform.GetWorldRotation(xform).ToWorldVec();
        var minimumDot = MathF.Cos(component.ScanArc * MathF.PI / 360f);
        var bestDistanceSquared = component.DetectionRange * component.DetectionRange;
        EntityUid? best = null;

        _hostileGridCandidates.Clear();
        _maps.FindGridsIntersecting(source.MapId, new Box2(source.Position - range, source.Position + range),
            ref _hostileGridCandidates, approx: true, includeMap: false);
        foreach (var grid in _hostileGridCandidates)
        {
            if (!TryGetHostileShuttle(grid, shooter, source.MapId, out _, out var body))
                continue;

            var offset = GetShuttleCenter(Transform(grid), body) - source.Position;
            var distanceSquared = offset.LengthSquared();
            if (distanceSquared > bestDistanceSquared || Vector2.Dot(forward, offset) < minimumDot * MathF.Sqrt(distanceSquared))
                continue;

            bestDistanceSquared = distanceSquared;
            best = grid;
        }
        _hostileGridCandidates.Clear();

        if (best != null)
            SetSeekerTarget((uid, component), best, xform);
    }

    private bool TryGetHostileShuttle(EntityUid target, EntityUid? shooter, MapId map,
        out MapGridComponent grid, out PhysicsComponent body)
    {
        grid = default!;
        body = default!;
        if (target == shooter || TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target) ||
            !TryComp(target, out grid!) || !_physicsQuery.TryComp(target, out body!) || Transform(target).MapID != map ||
            HasComp<RadarInterferenceComponent>(target) ||
            (TryComp<IFFComponent>(target, out var iff) && (iff.Flags & (IFFFlags.Hide | IFFFlags.HideLabelAlways)) != 0) ||
            (TryComp<TransformComponent>(shooter, out var shooterXform) && shooterXform.GridUid == target))
            return false;

        var pilot = shooter is { } owner ? _factions.GetFactionTarget(owner) : EntityUid.Invalid;
        if (TryComp<CompanyComponent>(target, out var company) && company.CompanyName.Id != "None" &&
            (HasCompany(pilot, company.CompanyName.Id) || HasCompany(shooterXform?.GridUid, company.CompanyName.Id)))
            return false;

        var hasFactions = TryComp<NpcFactionMemberComponent>(pilot, out var ourFaction) && ourFaction.Factions.Count != 0;
        TryComp<NpcFactionMemberComponent>(target, out var targetFaction);
        if (hasFactions && targetFaction != null &&
            (_factions.IsEntityFriendly((pilot, ourFaction), (target, targetFaction)) ||
             _factions.IsEntityFriendly((target, targetFaction), (pilot, ourFaction))))
            return false;

        if (TryComp<NpcDroneCleanupComponent>(target, out var drone))
            return !drone.Defeated && drone.Cores.Count != 0 && !HasComp<ShipOwnershipComponent>(target) &&
                   (iff == null || (iff.Flags & IFFFlags.IsPlayerShuttle) == 0);

        if (!hasFactions || targetFaction == null || !HasComp<ShuttleComponent>(target))
            return false;

        var factions = targetFaction.Factions;
        foreach (var faction in factions)
        {
            if (_factions.IsFactionHostile(faction.Id, (pilot, ourFaction)))
                return true;
        }
        return false;
    }

    private bool HasCompany(EntityUid? uid, string company) =>
        TryComp<CompanyComponent>(uid, out var affiliation) && affiliation.CompanyName.Id == company;

    private EntityUid? GetShooter(EntityUid projectile) =>
        _projectileQuery.TryComp(projectile, out var component) ? component.Shooter : null;

    private Vector2 GetShuttleCenter(TransformComponent xform, PhysicsComponent body) =>
        Vector2.Transform(body.LocalCenter, _transform.GetWorldMatrix(xform));
}
