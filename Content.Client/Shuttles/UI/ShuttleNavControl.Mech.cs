using System.Numerics;
using Content.Shared.Mech.Components;
using Robust.Client.Graphics;
using Robust.Shared.Physics.Systems;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private string _mechAimLabel = string.Empty;
    private float _mechAimRefresh;

    private Angle GetRadarHeading(EntityUid entity) => _transform.GetWorldRotation(entity) +
        (OnMechRadarFire != null ? Angle.FromDegrees(180) : Angle.Zero);

    private void DrawMechVectors(DrawingHandleScreen handle, EntityUid mech, Matrix3x2 worldToView)
    {
        var position = _transform.GetWorldPosition(mech);
        var origin = Vector2.Transform(position, worldToView);
        var forward = _transform.GetWorldRotation(mech).RotateVec(-Vector2.UnitY);
        var heading = Vector2.Normalize(Vector2.TransformNormal(forward, worldToView));
        DrawArrowLine(handle, origin, origin + heading * 26f * UIScale, Color.Orange, 7f * UIScale);

        if (EntManager.TryGetComponent<MechSpaceFlightComponent>(mech, out var flight))
            handle.DrawCircle(origin, flight.RadarFireRange * MinimapScale, Color.Orange.WithAlpha(0.35f), false);

        var velocity = EntManager.System<SharedPhysicsSystem>().GetMapLinearVelocity(mech);
        var velocityOnRadar = Vector2.TransformNormal(velocity, worldToView);
        if (velocityOnRadar.LengthSquared() > 1f)
        {
            var step = velocityOnRadar * MathF.Min(1f, 76f * UIScale / velocityOnRadar.Length());
            DrawArrowLine(handle, origin, origin + step, Color.Cyan, 6f * UIScale);
        }

        var angularVelocity = EntManager
            .System<SharedPhysicsSystem>()
            .GetMapAngularVelocity(mech);

        var angularDegrees = angularVelocity * 180f / MathF.PI;
        var telemetryScale = 0.72f * UIScale;
        var telemetryPosition = origin + new Vector2(12f, -18f) * UIScale;

        handle.DrawString(
            Font,
            telemetryPosition,
            $"VEL: {velocity.Length():F1} m/s",
            telemetryScale,
            Color.Cyan.WithAlpha(0.78f));

        handle.DrawString(
            Font,
            telemetryPosition + new Vector2(0f, 11f) * UIScale,
            $"ROT: {angularDegrees:F1}°/s",
            telemetryScale,
            Color.Orange.WithAlpha(0.78f));

        if (!_isMouseInside)
            return;

        var coordinates = GetMouseCoordinatesFromCenter();
        if (!coordinates.IsValid(EntManager))
            return;

        var target = _transform.ToMapCoordinates(coordinates).Position;
        var aim = Vector2.Transform(target, worldToView);
        var cross = 5f * UIScale;
        handle.DrawLine(origin, aim, Color.Orange.WithAlpha(0.65f));
        handle.DrawLine(aim - Vector2.UnitX * cross, aim + Vector2.UnitX * cross, Color.Orange);
        handle.DrawLine(aim - Vector2.UnitY * cross, aim + Vector2.UnitY * cross, Color.Orange);
        if (_mechAimRefresh <= 0f)
        {
            _mechAimRefresh = RadarUpdateInterval;
            _mechAimLabel = Loc.GetString("mech-radar-aim",
                ("x", target.X.ToString("F0")),
                ("y", target.Y.ToString("F0")));
        }
        handle.DrawString(Font, aim + new Vector2(cross + 3f, cross), _mechAimLabel, UIScale, Color.White);
    }
}
