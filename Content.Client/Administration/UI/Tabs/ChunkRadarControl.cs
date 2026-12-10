using System;
using System.Collections.Generic;
using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Maths;

namespace Content.Client.Administration.UI.Tabs;

/// <summary>
/// Simple radar-style view of loaded worldgen chunks for the selected map.
/// </summary>
public sealed class ChunkRadarControl : Control
{
    private IReadOnlyList<Vector2i> _chunks = Array.Empty<Vector2i>();
    private int _playerRadius;

    public void SetChunks(IReadOnlyList<Vector2i> chunks, int playerRadius)
    {
        _chunks = chunks;
        _playerRadius = Math.Max(0, playerRadius);
        InvalidateMeasure();
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var width = float.IsPositiveInfinity(availableSize.X) ? 320f : availableSize.X;
        var height = float.IsPositiveInfinity(availableSize.Y) ? 320f : availableSize.Y;
        var size = MathF.Max(240f, MathF.Min(width, height));
        return new Vector2(size, size);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var pixelSize = PixelSize;
        var size = MathF.Min(pixelSize.X, pixelSize.Y);
        if (size <= 10)
            return;

        var topLeft = PixelPosition + new Vector2((pixelSize.X - size) / 2f, (pixelSize.Y - size) / 2f);
        var area = new UIBox2(topLeft, topLeft + new Vector2(size, size));
        var origin = area.Center;
        var half = size / 2f - 10f;

        handle.DrawRect(area, new Color(10, 18, 14));
        handle.DrawRect(area, new Color(45, 80, 50), false);

        var range = Math.Max(4, _playerRadius + 1);
        foreach (var c in _chunks)
        {
            range = Math.Max(range, Math.Abs(c.X) + 1);
            range = Math.Max(range, Math.Abs(c.Y) + 1);
        }

        range = Math.Max(range, (int) MathF.Ceiling(range * 1.1f));
        var scale = half / range;

        var gridColor = new Color(35, 60, 40, 160);
        for (var i = -range; i <= range; i++)
        {
            var x = origin.X + i * scale;
            var y = origin.Y + i * scale;
            handle.DrawLine(new Vector2(x, origin.Y - half), new Vector2(x, origin.Y + half), gridColor);
            handle.DrawLine(new Vector2(origin.X - half, y), new Vector2(origin.X + half, y), gridColor);
        }

        var axisColor = new Color(90, 160, 90);
        handle.DrawLine(new Vector2(origin.X - half, origin.Y), new Vector2(origin.X + half, origin.Y), axisColor);
        handle.DrawLine(new Vector2(origin.X, origin.Y - half), new Vector2(origin.X, origin.Y + half), axisColor);

        if (_playerRadius > 0)
            handle.DrawCircle(origin, _playerRadius * scale, new Color(90, 180, 255, 60), false);

        handle.DrawCircle(origin, MathF.Max(2f, scale * 0.12f), new Color(255, 220, 80));

        var chunkColor = new Color(90, 255, 120, 190);
        var chunkBorder = new Color(170, 255, 180, 230);
        var pad = Math.Clamp(scale * 0.08f, 0.5f, 3f);
        foreach (var chunk in _chunks)
        {
            var cx = origin.X + chunk.X * scale;
            var cy = origin.Y - chunk.Y * scale;
            var box = new UIBox2(cx - scale / 2f + pad, cy - scale / 2f + pad, cx + scale / 2f - pad, cy + scale / 2f - pad);
            handle.DrawRect(box, chunkColor);
            handle.DrawRect(box, chunkBorder, false);
        }
    }
}
