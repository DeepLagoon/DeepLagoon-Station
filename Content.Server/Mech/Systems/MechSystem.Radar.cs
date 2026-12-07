using System.Numerics;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Interaction;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Systems;

public sealed partial class MechSystem
{
    [Dependency] private GunSystem _radarGuns = default!;
    [Dependency] private SharedCombatModeSystem _radarCombat = default!;
    [Dependency] private SharedInteractionSystem _radarInteraction = default!;
    [Dependency] private MobStateSystem _radarMobState = default!;
    [Dependency] private IGameTiming _mechTiming = default!;

    private void OnMechRadarFire(EntityUid uid, MechSpaceFlightComponent flight, MechRadarFireMessage args)
    {
        var pilot = args.Actor;
        if (!Equals(args.UiKey, RadarConsoleUiKey.Key) ||
            !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != pilot || !_radarMobState.IsAlive(pilot) ||
            !_radarCombat.IsInCombatMode(pilot) || !_actionBlocker.CanAttack(pilot) ||
            mech.Energy <= 0 || mech.IsPowerDisabled(_mechTiming.CurTime) || mech.BatterySlot.ContainedEntity == null ||
            mech.CurrentSelectedEquipment is not { } selected ||
            GetNetEntity(selected) != args.Equipment || !mech.EquipmentContainer.Contains(selected) ||
            !HasComp<GunComponent>(selected) ||
            !_radarGuns.TryGetGun(uid, out var gun) || gun.Comp.NextFire > _mechTiming.CurTime ||
            flight.NextRadarFireAttempt > _mechTiming.CurTime)
            return;

        var transform = Transform(uid);
        // Anchor the aim to the map so a delayed input cannot move it with the mech.
        if (transform.MapUid is not { } mapUid || args.Target.NetEntity != GetNetEntity(mapUid) ||
            !float.IsFinite(args.Target.X) || !float.IsFinite(args.Target.Y))
            return;

        var coordinates = new EntityCoordinates(mapUid, args.Target.Position);
        var target = _impactTransform.ToMapCoordinates(coordinates);
        var origin = _impactTransform.GetMapCoordinates(uid);
        var aim = target.Position - origin.Position;
        var maxRange = Math.Clamp(flight.RadarFireRange, 0f, SharedInteractionSystem.MaxRaycastRange);
        var distanceSquared = aim.LengthSquared();
        if (!float.IsFinite(distanceSquared) || distanceSquared <= 0.01f || maxRange <= 0f)
            return;

        // Check for near obstructions while keeping the actual cursor point for the gun.
        // Projectile travel is limited by the ammunition rather than the interaction ray.
        if (distanceSquared > maxRange * maxRange)
            target = new MapCoordinates(origin.Position + Vector2.Normalize(aim) * (maxRange - 0.001f), origin.MapId);

        var forward = _impactTransform.GetWorldRotation(transform).RotateVec(-Vector2.UnitY);
        if (flight.RadarFireArc < 360f &&
            Vector2.Dot(forward, aim / MathF.Sqrt(distanceSquared)) <
            MathF.Cos(Math.Clamp(flight.RadarFireArc, 0f, 360f) * MathF.PI / 360f))
            return;

        // The gun checks ammunition after its shot-attempt handlers can draw power from the chassis.
        flight.NextRadarFireAttempt = _mechTiming.CurTime + TimeSpan.FromSeconds(0.1);
        if (!_radarInteraction.InRangeUnobstructed(origin, target, maxRange, predicate: hit => hit == uid))
            return;

        _radarGuns.AttemptShoot(uid, gun.Owner, gun.Comp, coordinates);
    }
}
