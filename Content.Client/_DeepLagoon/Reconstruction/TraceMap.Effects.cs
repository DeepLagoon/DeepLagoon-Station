using System.Linq;
using System.Numerics;
using Content.Shared._DeepLagoon.Reconstruction;
using Robust.Client.Graphics;

namespace Content.Client._DeepLagoon.Reconstruction;

public sealed partial class TraceMap
{
    private sealed record Bubble(long Time, int Index, string[] Lines, Color Color);
    private readonly List<Bubble> _bubbles = new();
    private readonly List<(ItemCue Cue, TraceIcon Icon, int Actor)> _items = new();
    private readonly List<TraceRow> _effects = new();
    private readonly Dictionary<int, string> _previewIcons = new();
    private double _effectTime;

    internal readonly record struct ItemCue(TraceKind Kind, int Id, int Actor, long At, Vector2 Start, Vector2 End,
        long Landed = 0);

    private void SetEffects(TraceFrame? before, TraceFrame? frame)
    {
        if (frame == null || ReferenceEquals(before?.Scene, frame.Scene)) return;
        var continuous = before != null && before.Round == frame.Round && before.Map == frame.Map &&
            before.Preview == frame.Preview && frame.Playing && frame.At - before.At is > 0 and <= 1000 &&
            (frame.Action == TraceAction.Advance || frame.Preview);
        _effectTime = continuous ? before!.At : frame.At;
        _items.Clear();
        _bubbles.Clear();
        // A preview contains one second per packet. Live/archived scene packets already
        // carry their own sliding window. Never carry data across a seek or into a clip.
        if (!frame.Preview || !continuous)
        {
            _effects.Clear();
            _previewIcons.Clear();
        }
        else
            _effects.RemoveAll(r => r.Time < frame.At - 10000);

        if (frame.Preview)
            foreach (var (id, proto) in frame.Prototypes) _previewIcons[id] = proto;
        foreach (var e in frame.Scene)
        {
            if (e.Time > frame.At || e.Map != frame.Map || e.Map == 0) continue;
            if (e.Kind is TraceKind.Chat or TraceKind.Pickup or TraceKind.Drop ||
                e.Kind == TraceKind.Action && e.Text is "бросок" or "конец броска" or "попадание при броске")
                _effects.Add(e);
        }
        if (_effects.Count == 0) return;
        var actors = new Dictionary<int, int>();
        for (var i = 0; i < frame.Markers.Length; i++)
            if (IsPerson(frame.Markers[i].Shape)) actors[frame.Markers[i].Id] = i;

        foreach (var e in _effects.Where(e => e.Kind == TraceKind.Chat && e.Time >= frame.At - 5000 && actors.ContainsKey(e.Actor))
                     .OrderByDescending(e => e.Actor == frame.Selected).ThenByDescending(e => e.Time))
        {
            if (Speech(e.Text) is not { } speech) continue;
            _bubbles.Add(new Bubble(e.Time, actors[e.Actor], Wrap(speech.Text), speech.Color));
        }
        var icons = frame.Preview ? _previewIcons : frame.Prototypes;
        foreach (var cue in ItemCues(_effects))
        {
            if (Math.Max(cue.At, cue.Landed) < frame.At - 2500) continue;
            var sample = cue.Landed > _effectTime && cue.At < _effectTime ? cue with { At = (long)_effectTime } : cue;
            _items.Add((sample, new TraceIcon(icons.GetValueOrDefault(cue.Id)), actors.GetValueOrDefault(cue.Actor, -1)));
        }
    }

    internal static (string Text, Color Color)? Speech(string text)
    {
        // Only in-character, audible events. All display text is plain, including markup-like input.
        var parts = text.Split(" · ", 3, StringSplitOptions.None);
        if (parts.Length < 3) return null;
        switch (parts[0])
        {
            case "Речь": return (parts[2], Color.White);
            case "Шёпот": return ("(шёпот) " + parts[2], Color.FromHex("#BFCAD6"));
            case "Эмоция": return ("* " + parts[2] + " *", Color.FromHex("#F7C580"));
            case "Радио":
                var radio = parts[2].Split(" · ", 2, StringSplitOptions.None);
                if (radio.Length == 2) return ($"[{parts[1]}] {radio[1]}", Color.FromHex("#72E6BF"));
                break;
        }
        return null;
    }

    private static string[] Wrap(string text)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var lines = new List<string>(4);
        while (text.Length > 31 && lines.Count < 3)
        {
            var n = text.LastIndexOf(' ', 31);
            if (n < 12) n = char.IsLowSurrogate(text[31]) ? 30 : 31;
            lines.Add(text[..n]);
            text = text[n..].TrimStart();
        }
        lines.Add(text.Length <= 31 ? text : text[..(char.IsLowSurrogate(text[30]) ? 29 : 30)] + "…");
        return lines.ToArray();
    }

    internal static IEnumerable<ItemCue> ItemCues(IEnumerable<TraceRow> events)
    {
        // A real throw may also emit DroppedEvent. Match within the same simulation tick,
        // and never use the item's later world position as evidence of its landing.
        foreach (var group in events.Where(e => e.Subject > 0 && e.Kind is TraceKind.Pickup or TraceKind.Drop or TraceKind.Action)
                     .GroupBy(e => (e.Subject, e.Actor, e.Map)))
        {
            var starts = group.Where(e => e.Kind == TraceKind.Action && e.Text == "бросок").Select(e => e.Tick).ToHashSet();
            TraceRow? thrown = null;
            foreach (var e in group.OrderBy(e => e.Time).ThenBy(e => e.Tick).ThenBy(e => e.Text == "бросок" ? 0 : 1))
            {
                var point = new Vector2(e.X, e.Y);
                if (e.Kind is TraceKind.Drop or TraceKind.Pickup)
                {
                    if (e.Kind == TraceKind.Drop && starts.Contains(e.Tick)) continue;
                    thrown = null;
                    yield return new(e.Kind, e.Subject, e.Actor, e.Time, point, point);
                }
                else if (e.Text == "бросок")
                    thrown = e;
                else if (thrown != null && e.Text is "конец броска" or "попадание при броске")
                {
                    yield return new(TraceKind.Action, e.Subject, e.Actor, thrown.Time, new(thrown.X, thrown.Y), point, e.Time);
                    thrown = null;
                }
            }
            if (thrown != null)
            {
                var origin = new Vector2(thrown.X, thrown.Y);
                yield return new(TraceKind.Action, thrown.Subject, thrown.Actor, thrown.Time, origin, origin);
            }
        }
    }

    private void DrawItems(DrawingHandleScreen h, Vector2 origin, Vector2 center, float scale)
    {
        foreach (var (cue, icon, actor) in _items)
        {
            var age = (float)(_effectTime - cue.At);
            var duration = cue.Kind == TraceKind.Pickup ? 1500f : 700f;
            if (cue.Landed != 0)
            {
                // The destination is known only after a hit or landing. When the flight spans
                // packets, fit it into the ending sample instead of replaying it on every frame.
                var start = Math.Max(cue.At, cue.Landed - 900);
                age = (float)(_effectTime - start);
                duration = Math.Max(350, cue.Landed - start);
            }
            if (age < 0 || age > duration) continue;
            var t = age / duration;
            var pos = origin + (cue.Start - center) * Flip * scale;
            var alpha = 1f - t;
            if (cue.Kind == TraceKind.Pickup)
            {
                if (actor >= 0) pos = origin + (_motion[actor].Position - center) * Flip * scale;
                pos.Y -= t * 9 * UIScale;
            }
            else if (cue.Kind == TraceKind.Drop)
            {
                pos.Y += (t * t * 16 - 6) * UIScale;
                alpha = Math.Min(1, (1 - t) * 3);
            }
            else if (cue.Start != cue.End)
            {
                pos += (cue.End - cue.Start) * Flip * (scale * t);
                pos.Y -= MathF.Sin(MathF.PI * t) * 10 * UIScale;
                alpha = Math.Min(1, (1 - t) * 6);
            }
            icon.Draw(h, pos, Math.Clamp(scale * 1.3f, 16 * UIScale, 26 * UIScale), alpha);
        }
    }

    private void DrawSpeech(DrawingHandleScreen h, Vector2 origin, Vector2 center, float scale)
    {
        var count = 0;
        foreach (var bubble in _bubbles)
        {
            var age = (float)(_effectTime - bubble.Time);
            if (age is < 0 or >= 4000) continue;
            var p = origin + (_motion[bubble.Index].Position - center) * Flip * scale;
            if (p.X < 0 || p.X > PixelWidth || p.Y < 0 || p.Y > PixelHeight) continue;
            var opacity = Math.Clamp((4000 - age) / 250, 0, 1);
            var width = 0f;
            foreach (var line in bubble.Lines) width = Math.Max(width, h.GetDimensions(_font, line, UIScale).X);
            var size = new Vector2(width + 14 * UIScale, (18 * bubble.Lines.Length + 6) * UIScale);
            var start = p - new Vector2(size.X * .5f, size.Y + Math.Max(17 * UIScale, .62f * scale));
            start.X = Math.Clamp(start.X, 2 * UIScale, Math.Max(2 * UIScale, PixelWidth - size.X - 2 * UIScale));
            var area = UIBox2.FromDimensions(start, size);
            // Stack above the speaker's label and nearby speech, leaving the map header free.
            for (var i = 0; i < _labels.Count && start.Y >= 20 * UIScale; i++)
            {
                if (!area.Intersects(_labels[i])) continue;
                start.Y = _labels[i].Top - size.Y - 3 * UIScale;
                area = UIBox2.FromDimensions(start, size);
                i = -1;
            }
            if (start.Y < 20 * UIScale)
            {
                start.Y = p.Y + 17 * UIScale;
                area = UIBox2.FromDimensions(start, size);
                if (area.Bottom > PixelHeight - 20 * UIScale || _labels.Exists(a => a.Intersects(area))) continue;
            }
            _labels.Add(area);
            var edge = new Vector2(Math.Clamp(p.X, start.X + 4 * UIScale, start.X + size.X - 4 * UIScale),
                start.Y > p.Y ? area.Top : area.Bottom);
            h.DrawLine(edge, Vector2.Lerp(edge, p, .65f), bubble.Color.WithAlpha(.65f * opacity));
            h.DrawRect(area, Sea.WithAlpha(.96f * opacity));
            h.DrawRect(area, bubble.Color.WithAlpha(.65f * opacity), false);
            var cursor = start + new Vector2(7, 3) * UIScale;
            foreach (var line in bubble.Lines)
            {
                h.DrawString(_font, cursor, line, UIScale, bubble.Color.WithAlpha(opacity));
                cursor.Y += 18 * UIScale;
            }
            if (++count == 14) break;
        }
    }
}
