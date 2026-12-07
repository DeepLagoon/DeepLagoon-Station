using System.Numerics;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Physics.Systems;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private string _mechAimLabel = string.Empty;
    private float _mechAimRefresh;
    private readonly List<MechAimContact> _mechAimContacts = new();
    private (NetEntity Entity, Vector2 Aim)? _mechLead;
    private bool IsMechRadar => OnMechRadarFire != null;

    private readonly record struct MechAimContact(NetEntity Entity, Vector2 Position, Vector2? SampledVelocity);

    private Angle GetRadarHeading(EntityUid entity) => _transform.GetWorldRotation(entity) +
        (OnMechRadarFire != null ? Angle.FromDegrees(180) : Angle.Zero);

    private void DrawMechVectors(DrawingHandleScreen handle, EntityUid mech, Matrix3x2 worldToView)
    {
        var position = _transform.GetWorldPosition(mech);
        var origin = Vector2.Transform(position, worldToView);
        var forward = _transform.GetWorldRotation(mech).RotateVec(-Vector2.UnitY);
        var heading = Vector2.Normalize(Vector2.TransformNormal(forward, worldToView));
        DrawArrowLine(handle, origin, origin + heading * 26f * UIScale, Color.Orange, 7f * UIScale);

        if (ShowIFFDetailed && EntManager.TryGetComponent<MechSpaceFlightComponent>(mech, out var flight))
            handle.DrawCircle(origin, flight.RadarFireRange * MinimapScale, Color.Orange.WithAlpha(0.35f), false);

        var velocity = EntManager.System<SharedPhysicsSystem>().GetMapLinearVelocity(mech);
        var velocityOnRadar = Vector2.TransformNormal(velocity, worldToView);
        if (velocityOnRadar.LengthSquared() > 1f)
        {
            var step = velocityOnRadar * MathF.Min(1f, 76f * UIScale / velocityOnRadar.Length());
            DrawArrowLine(handle, origin, origin + step, Color.Cyan, 6f * UIScale);
        }

        if (ShowIFFDetailed)
        {
            var angularDegrees = EntManager.System<SharedPhysicsSystem>().GetMapAngularVelocity(mech) * 180f / MathF.PI;
            var telemetryScale = 0.72f * UIScale;
            var telemetryPosition = origin + new Vector2(12f, -18f) * UIScale;
            handle.DrawString(Font, telemetryPosition, $"VEL: {velocity.Length():F1} m/s", telemetryScale, Color.Cyan.WithAlpha(0.78f));
            handle.DrawString(Font, telemetryPosition + new Vector2(0f, 11f) * UIScale,
                $"ROT: {angularDegrees:F1}°/s", telemetryScale, Color.Orange.WithAlpha(0.78f));
        }

        if (!_isMouseInside)
            return;

        var coordinates = GetMouseCoordinatesFromCenter();
        if (!coordinates.IsValid(EntManager))
            return;

        var target = _transform.ToMapCoordinates(coordinates).Position;
        var aim = Vector2.Transform(target, worldToView);
        var cross = 5f * UIScale;
        if (ShowIFFDetailed)
            handle.DrawLine(origin, aim, Color.Orange.WithAlpha(0.5f));
        handle.DrawLine(aim - Vector2.UnitX * cross, aim + Vector2.UnitX * cross, Color.Orange);
        handle.DrawLine(aim - Vector2.UnitY * cross, aim + Vector2.UnitY * cross, Color.Orange);
        if (!ShowIFFDetailed)
            return;

        if (_mechAimRefresh <= 0f)
        {
            _mechAimRefresh = RadarUpdateInterval;
            _mechAimLabel = Loc.GetString("mech-radar-aim",
                ("x", target.X.ToString("F0")),
                ("y", target.Y.ToString("F0")));
        }
        handle.DrawString(Font, aim + new Vector2(cross + 3f, cross), _mechAimLabel, UIScale, Color.White);
    }

    private MechAimContact? FindMechAimContact(Vector2 cursor, (NetEntity Entity, Vector2 Aim)? previous)
    {
        MechAimContact? closest = null;
        var best = float.PositiveInfinity;
        foreach (var contact in _mechAimContacts)
        {
            var distance = Vector2.DistanceSquared(cursor, contact.Position);
            if (previous is { } lead && lead.Entity == contact.Entity)
                distance = MathF.Min(distance, Vector2.DistanceSquared(cursor, lead.Aim));

            if (distance >= best)
                continue;

            best = distance;
            closest = contact;
        }

        return closest;
    }

    private NetEntity? GetMechAimCandidate(EntityCoordinates coordinates)
    {
        if (!ShowIFF || !coordinates.IsValid(EntManager))
            return null;

        var cursor = _transform.ToMapCoordinates(coordinates).Position;
        return FindMechAimContact(cursor, _mechLead)?.Entity;
    }

    private void DrawMechLead(DrawingHandleScreen handle, EntityUid mech, Matrix3x2 worldToView)
    {
        var previous = _mechLead;
        _mechLead = null;
        if (!ShowIFF || !_isMouseInside || _mechAimContacts.Count == 0 ||
            !EntManager.System<SharedGunSystem>().TryGetGun(mech, out var gun))
            return;

        var coordinates = GetMouseCoordinatesFromCenter();
        if (!coordinates.IsValid(EntManager) ||
            FindMechAimContact(_transform.ToMapCoordinates(coordinates).Position, previous) is not { } contact)
            return;

        var velocity = contact.SampledVelocity;
        if (velocity == null && EntManager.TryGetEntity(contact.Entity, out var entity))
            velocity = EntManager.System<SharedPhysicsSystem>().GetMapLinearVelocity(entity.Value);
        if (velocity == null || !EntManager.System<MechBallisticsSystem>()
                .TryGetAim(mech, gun, contact.Position, velocity.Value, out var aim))
            return;

        _mechLead = (contact.Entity, aim);
        var marker = Vector2.Transform(aim, worldToView);
        if (Vector2.DistanceSquared(aim, contact.Position) <= 0.01f ||
            !SignatureInView(marker, PixelSize, CircularRadar, ScaledMinimapRadius))
            return;

        var target = Vector2.Transform(contact.Position, worldToView);
        var color = Color.Cyan.WithAlpha(0.85f);
        handle.DrawLine(target, marker, color.WithAlpha(0.55f));
        handle.DrawCircle(marker, 5f * UIScale, color, false);
    }
}
