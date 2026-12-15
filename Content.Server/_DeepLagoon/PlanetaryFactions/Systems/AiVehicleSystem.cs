using System;
using System.Numerics;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class AiVehicleSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<AiVehicleComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var vehicle, out var xform))
        {
            if (now < vehicle.NextUpdateTime) continue;
            vehicle.NextUpdateTime = now + vehicle.UpdateInterval;
            Dirty(uid, vehicle);
            UpdateVehicle(uid, vehicle, xform);
        }
    }

    private void UpdateVehicle(EntityUid uid, AiVehicleComponent vehicle, TransformComponent xform)
    {
        if (vehicle.Commander == null || !Exists(vehicle.Commander.Value) || !HasComp<HqCommanderComponent>(vehicle.Commander.Value))
        {
            vehicle.State = AiVehicleState.Idle;
            return;
        }

        if (vehicle.State is AiVehicleState.Idle or AiVehicleState.Disabled)
            return;

        if (vehicle.State is AiVehicleState.DeployingTroops)
        {
            vehicle.AssignedSquadMembers.RemoveAll(m => !Exists(m));
            vehicle.State = vehicle.AssignedSquadMembers.Count == 0 && vehicle.EvacuateOnSquadWipe
                ? AiVehicleState.ReturningToBase
                : AiVehicleState.FireSupport;
            return;
        }

        var destination = ResolveDestination(vehicle, xform);
        if (destination == null)
        {
            if (vehicle.State is AiVehicleState.ReturningToBase or AiVehicleState.Evacuating)
                vehicle.State = AiVehicleState.Idle;
            return;
        }

        var worldPos = _transform.GetWorldPosition(xform);
        var dest = destination.Value;
        var delta = dest - worldPos;
        var dist = delta.Length();

        if (vehicle.State == AiVehicleState.MovingToDropoff && vehicle.TargetTile != null)
        {
            var targetWorld = new Vector2(vehicle.TargetTile.Value.X + 0.5f, vehicle.TargetTile.Value.Y + 0.5f);
            if ((targetWorld - worldPos).Length() <= vehicle.SafeDropoffDistance)
            {
                vehicle.State = AiVehicleState.DeployingTroops;
                return;
            }
        }

        if (dist <= 1.2f)
        {
            if (vehicle.State is AiVehicleState.MovingToDropoff)
                vehicle.State = AiVehicleState.DeployingTroops;
            else if (vehicle.State is AiVehicleState.ReturningToBase or AiVehicleState.Evacuating)
                vehicle.State = AiVehicleState.Idle;
            return;
        }

        var step = Vector2.Normalize(delta) * MathF.Min(3.5f, dist);
        _transform.SetWorldPosition(xform, worldPos + step);
    }

    private Vector2? ResolveDestination(AiVehicleComponent vehicle, TransformComponent xform)
    {
        if (vehicle.State is AiVehicleState.ReturningToBase or AiVehicleState.Evacuating)
        {
            if (vehicle.HomeBase != null && TryComp<TransformComponent>(vehicle.HomeBase.Value, out var hx) && hx.MapID == xform.MapID)
                return _transform.GetWorldPosition(hx);
            return null;
        }

        if (vehicle.TargetTile == null)
            return null;

        var targetWorld = new Vector2(vehicle.TargetTile.Value.X + 0.5f, vehicle.TargetTile.Value.Y + 0.5f);
        if (vehicle.State != AiVehicleState.MovingToDropoff)
            return targetWorld;

        var worldPos = _transform.GetWorldPosition(xform);
        var dir = worldPos - targetWorld;
        if (dir.LengthSquared() < 0.001f) dir = new Vector2(1, 0);
        dir = Vector2.Normalize(dir);
        return targetWorld + dir * vehicle.SafeDropoffDistance;
    }
}
