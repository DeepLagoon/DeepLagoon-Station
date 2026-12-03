using System.Numerics;
using Content.Client._Mono.FireControl.UI;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Shared.IoC;
using Robust.Shared.Timing;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;

namespace Content.Client._DeepLagoon.Shuttles;

/// <summary>One radar for piloting and aiming, with a lightweight CRT overlay.</summary>
public sealed class CombatShuttleNavControl : FireControlNavControl
{
    protected override bool Draggable => false;

    private float _sweep;
    private float _noiseTime;
    public void StopFiring() => _isMouseDown = false;

    public CombatShuttleNavControl()
    {
        RectClipContent = true;
        DefaultCursorShape = Robust.Client.UserInterface.Control.CursorShape.Crosshair;
    }

    protected override void VisibilityChanged(bool newVisible)
    {
        base.VisibilityChanged(newVisible);
        if (!VisibleInTree)
            _isMouseDown = false;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        if (!VisibleInTree)
        {
            _isMouseDown = false;
            return;
        }
        // Releasing the mouse outside the viewport must also stop a held burst.
        if (_isMouseDown && !IoCManager.Resolve<IInputManager>().IsKeyDown(Keyboard.Key.MouseLeft))
            _isMouseDown = false;
        base.FrameUpdate(args);
        _sweep = (_sweep + args.DeltaSeconds / 5f) % 1f;
        _noiseTime += args.DeltaSeconds;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (PixelSize.X <= 0 || PixelSize.Y <= 0)
            return;
        handle.UseShader(null);
        DrawPilotSpeed(handle);

        // Fixed upper bound on draw work; no noise textures or off-screen render targets.
        var step = MathF.Max(4f, PixelSize.Y / 96f);
        for (var y = 0f; y < PixelSize.Y; y += step)
            handle.DrawLine(new Vector2(0, y), new Vector2(PixelSize.X, y), new Color(0, 0.025f, 0.01f, 0.06f));

        var scanY = _sweep * PixelSize.Y;
        handle.DrawRect(new UIBox2(0, scanY, PixelSize.X, MathF.Min(PixelSize.Y, scanY + 3)), new Color(0.2f, 0.6f, 0.8f, 0.025f));
        // Sparse deterministic phosphor noise, refreshed at 12 Hz. No allocations,
        // textures, random-number service or full-screen postprocessing.
        var seed = (uint)(_noiseTime * 12) + 1;
        for (var i = 0; i < 48; i++)
        {
            seed = seed * 1664525u + 1013904223u;
            var x = (seed & 65535) / 65535f * MathF.Max(0, PixelSize.X - 2);
            seed = seed * 1664525u + 1013904223u;
            var y = (seed & 65535) / 65535f * MathF.Max(0, PixelSize.Y - 1);
            handle.DrawRect(new UIBox2(x, y, x + 2, y + 1), new Color(0.5f, 0.8f, 1f, 0.04f));
        }
        for (var edge = 0; edge < 4; edge++)
        {
            var inset = edge * 4f;
            if (inset * 2 >= MathF.Min(PixelSize.X, PixelSize.Y))
                break;
            handle.DrawRect(new UIBox2(inset, inset, PixelSize.X - inset, PixelSize.Y - inset),
                new Color(0, 0.03f, 0.015f, 0.16f), filled: false);
        }
    }

    private void DrawPilotSpeed(DrawingHandleScreen handle)
    {
        if (!PilotReadouts || _coordinates == null || _rotation == null || _consoleEntity is not { } console
            || !EntManager.TryGetComponent<TransformComponent>(console, out var consoleXform)
            || consoleXform.GridUid is not { } grid
            || !EntManager.TryGetComponent<PhysicsComponent>(grid, out var body)) return;
        var transform = EntManager.System<SharedTransformSystem>();
        var origin = transform.ToMapCoordinates(_coordinates.Value).Offset(_rotation.Value.RotateVec(Offset));
        var worldToView = Matrix3Helpers.CreateTranslation(-origin.Position) * Matrix3Helpers.CreateRotation(-_rotation.Value)
            * Matrix3x2.CreateScale(new Vector2(MinimapScale, -MinimapScale)) * Matrix3x2.CreateTranslation(MidPointVector);
        var center = Vector2.Transform(transform.ToMapCoordinates(new EntityCoordinates(grid, body.LocalCenter)).Position, worldToView);
        var speed = $"{body.LinearVelocity.Length():0.0} м/с";
        var angular = -MathHelper.RadiansToDegrees(body.AngularVelocity);
        var rotation = MathF.Abs(angular) >= 0.05f ? $"ω {angular:+0.0;-0.0} °/с" : null;
        var scale = 0.9f * UIScale;
        var size = handle.GetDimensions(Font, speed, scale);
        if (rotation != null) size = Vector2.Max(size, handle.GetDimensions(Font, rotation, scale));
        var position = center + new Vector2(40, -8) * UIScale;
        if (position.X + size.X > PixelSize.X - 8 * UIScale) position.X = center.X - size.X - 40 * UIScale;
        position = Vector2.Clamp(position, Vector2.One * 4 * UIScale, Vector2.Max(Vector2.One * 4 * UIScale, PixelSize - new Vector2(size.X + 4, size.Y * 2 + 4)));
        handle.DrawString(Font, position, speed, scale, Color.FromHex("#D6EDF0"));
        if (rotation != null) handle.DrawString(Font, position + new Vector2(0, size.Y + 3 * UIScale), rotation, scale, Color.FromHex("#B9E2E8"));
    }
}
