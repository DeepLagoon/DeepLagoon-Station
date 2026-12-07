using System.Numerics;
using Content.Shared._Mono.Radar;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private void DrawRadarInterference(DrawingHandleScreen handle, Vector2 cell, Vector2 center,
        BlipConfig config, Matrix3x2 worldToView, uint frame)
    {
        var extent = config.Bounds.Size * MinimapScale;
        var screen = new Box2(-extent, PixelSize + extent);
        if (!screen.Contains(center))
            return;

        // Keep the pattern stable while panning and advance it independently of radar polls.
        var seed = unchecked((uint)(int)cell.X * 1664525u + (uint)(int)cell.Y * 1013904223u + frame);
        var width = Math.Clamp(extent.X * 0.2f, 3f * UIScale, 32f * UIScale);
        for (var i = 0; i < 24; i++)
        {
            var offset = new Vector2(NextInterferenceValue(ref seed), NextInterferenceValue(ref seed));
            var point = center + Vector2.TransformNormal(config.Bounds.BottomLeft + offset * config.Bounds.Size, worldToView);
            var length = width * (0.25f + NextInterferenceValue(ref seed) * 0.75f);
            var alpha = config.Color.A * (0.25f + NextInterferenceValue(ref seed) * 0.75f);
            if (SignatureInView(point, PixelSize, CircularRadar, ScaledMinimapRadius))
                handle.DrawRect(new UIBox2(point, point + new Vector2(length, UIScale)), config.Color.WithAlpha(alpha));
        }
    }

    private static float NextInterferenceValue(ref uint seed)
    {
        seed = unchecked(seed * 1664525u + 1013904223u);
        return (seed >> 16) / 65536f;
    }
}
