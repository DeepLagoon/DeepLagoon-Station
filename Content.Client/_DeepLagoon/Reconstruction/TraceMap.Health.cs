using System.Linq;
using System.Numerics;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Mobs;
using Robust.Client.Graphics;

namespace Content.Client._DeepLagoon.Reconstruction;

public sealed partial class TraceMap
{
    internal TraceCombat Combat { get; private set; } = new(new TraceFrame());
    private sealed record Plate(int Index, string Name, string Health, string Damage, TraceVitals Vitals);
    private readonly List<Plate> _plates = new();
    private readonly List<Vector2> _centers = new();
    private static bool IsBody(TraceMarker marker) =>
        marker.Shape is TraceShape.Person or TraceShape.Body or TraceShape.Npc;

    private string DamageText(int id) =>
        Combat.Damage.TryGetValue(id, out var value) ? $"  −{value:0.##}" : "";

    private void SetCombat(TraceFrame? frame)
    {
        _plates.Clear();
        if (frame == null) return;
        Combat = new TraceCombat(frame);
        if (frame.Preview) return;
        foreach (var i in Enumerable.Range(0, frame.Markers.Length).Where(i => IsBody(frame.Markers[i]))
                     .OrderByDescending(i => frame.Markers[i].Id == frame.Selected || frame.Markers[i].Id == frame.Focus)
                     .ThenByDescending(i => Combat.Participants.Contains(frame.Markers[i].Id))
                     .ThenByDescending(i => frame.Markers[i].Shape == TraceShape.Person)
                     .ThenBy(i => frame.Markers[i].Id))
        {
            var id = frame.Markers[i].Id;
            var name = Combat.Name(id);
            if (name.Length > 23) name = name[..22] + "…";
            var v = frame.Vitals.GetValueOrDefault(id);
            _plates.Add(new Plate(i, name, TraceCombat.Health(v), DamageText(id), v));
        }
    }

    private void DrawHealth(DrawingHandleScreen h, TraceFrame frame, Vector2 origin, Vector2 center, float scale)
    {
        var pad = 4 * UIScale;
        var gap = Math.Clamp(.34f * scale, 4 * UIScale, 11 * UIScale) + pad;
        _centers.Clear();
        foreach (var plate in _plates)
            _centers.Add(origin + (_motion[plate.Index].Position - center) * Flip * scale);
        for (var i = 0; i < _plates.Count; i++)
        {
            var plate = _plates[i];
            var p = _centers[i];
            if (p.X < 0 || p.X > PixelWidth || p.Y < 0 || p.Y > PixelHeight) continue;
            var selected = plate.Index == _focusIndex;
            var hovered = frame.Markers[plate.Index].Id == _hover;
            var v = plate.Vitals;
            var tint = v.State switch
            {
                MobState.Dead => Muted,
                MobState.Critical => Hit,
                _ when !v.Known => Muted,
                _ when v.Remaining < v.Critical * .3f => Amber,
                _ => People
            };
            var line = 17 * UIScale;
            var nameWidth = h.GetDimensions(_font, plate.Name, UIScale).X;
            var hpWidth = h.GetDimensions(_font, plate.Health, UIScale).X;
            var damageWidth = plate.Damage.Length > 0 ? h.GetDimensions(_font, plate.Damage, UIScale).X : 0;
            var size = new Vector2(Math.Max(nameWidth + damageWidth, hpWidth) + 2 * pad,
                line * 2 + (v.Known ? 10 : 4) * UIScale);
            if (!TryPlace(p, size, gap, out var box)) continue;
            _labels.Add(box);
            var accent = selected ? Crosshair : hovered ? Color.White : damageWidth > 0 ? Hit : People;
            var edge = new Vector2(Math.Clamp(p.X, box.Left + pad, box.Right - pad), box.Top > p.Y ? box.Top : box.Bottom);
            h.DrawLine(edge, Vector2.Lerp(edge, p, .92f), accent.WithAlpha(.78f));
            h.DrawRect(box, Sea.WithAlpha(.96f));
            h.DrawRect(box, accent.WithAlpha(selected || hovered ? 1f : .45f), false);
            var pos = new Vector2(box.Left + pad, box.Top + UIScale);
            h.DrawString(_font, pos, plate.Name, UIScale, selected ? Crosshair : Color.White);
            if (damageWidth > 0)
                h.DrawString(_font, pos + new Vector2(nameWidth, 0), plate.Damage, UIScale, Hit);
            h.DrawString(_font, pos + new Vector2(0, line), plate.Health, UIScale, tint);
            if (!v.Known) continue;
            var bar = new Vector2(pos.X, box.Bottom - 7 * UIScale);
            var full = new Vector2(size.X - pad * 2, 4 * UIScale);
            h.DrawRect(UIBox2.FromDimensions(bar, full), Wall.WithAlpha(.5f));
            full.X *= Math.Clamp((float)v.Remaining / v.Critical, 0, 1);
            if (full.X > 0) h.DrawRect(UIBox2.FromDimensions(bar, full), tint);
        }
    }

    // Above first, then stagger adjacent labels. A leader line always points back
    // to the marker. In a packed crowd the hover tooltip remains available.
    private bool TryPlace(Vector2 p, Vector2 size, float gap, out UIBox2 box)
    {
        var step = size.Y + 3 * UIScale;
        for (var n = 0; n < 24; n++)
        {
            var x = p.X - size.X * .5f + ((n % 3) switch { 1 => .65f, 2 => -.65f, _ => 0f }) * size.X;
            var y = n / 3 % 2 == 0 ? p.Y - gap - size.Y - (n / 6) * step : p.Y + gap + (n / 6) * step;
            if (y < 20 * UIScale || y + size.Y > PixelHeight - 20 * UIScale) continue;
            x = Math.Clamp(x, 0, Math.Max(0, PixelWidth - size.X));
            box = UIBox2.FromDimensions(new Vector2(x, y), size);
            var blocked = false;
            foreach (var previous in _labels)
                if (previous.Intersects(box)) { blocked = true; break; }
            if (blocked) continue;
            foreach (var pos in _centers)
                if (Math.Abs(pos.X - x - size.X / 2) < size.X / 2 + gap &&
                    Math.Abs(pos.Y - y - size.Y / 2) < size.Y / 2 + gap - .5f) { blocked = true; break; }
            if (!blocked) return true;
        }
        box = default;
        return false;
    }

    private void DrawArrow(DrawingHandleScreen h, Vector2 a, Vector2 b, Color color)
    {
        var distance = Vector2.Distance(a, b);
        if (distance < .01f || !float.IsFinite(distance)) return;
        var direction = (b - a) / distance;
        var normal = new Vector2(-direction.Y, direction.X);
        var tip = Vector2.Lerp(a, b, .68f);
        var length = Math.Min(7 * UIScale, distance * .38f);
        var wing = normal * (length * .6f);
        var tail = tip - direction * length;
        h.DrawLine(a, b, color);
        h.DrawLine(tip, tail + wing, color);
        h.DrawLine(tip, tail - wing, color);
    }
}
