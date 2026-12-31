using System.Numerics;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Doors.Components;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._DeepLagoon.Reconstruction;

/// <summary>Renders only the review room's historical frame. Never queries the live client world.</summary>
public sealed partial class TraceMap : Control
{
    private static readonly Color Sea = Color.FromHex("#0D1822");
    private static readonly Color Tile = Color.FromHex("#263B49");
    private static readonly Color Wall = Color.FromHex("#72899B");
    private static readonly Color Glass = Color.FromHex("#88BED5");
    private static readonly Color People = Color.FromHex("#62EDCD");
    private static readonly Color Ghost = Color.FromHex("#B398F2");
    private static readonly Color Prop = Color.FromHex("#8AC2FF");
    private static readonly Color Amber = Color.FromHex("#FFC767");
    private static readonly Color Hit = Color.FromHex("#FF6E66");
    private static readonly Color Muted = Color.FromHex("#9DB5C7");
    private static readonly Color Crosshair = Color.FromHex("#F7F9D8");
    private static readonly Vector2 Flip = new(1, -1);
    private readonly Font _font;
    private readonly List<Vector2> _tiles = new(768);
    private readonly Vector2[] _quad = new Vector2[4];
    private readonly List<UIBox2> _labels = new();
    private readonly List<TraceMarker> _hits = new();
    private Vector2? _down;
    private Vector2 _drag;
    private bool _panning;
    private int _focusIndex = -1;
    private int _hover;
    private readonly TraceMotion _motion = new();
    private Vector2? _cursor;
    private TraceFrame? _frame;
    private int _radius;
    private float Scale => Math.Max(.01f, Math.Min(PixelWidth, PixelHeight - 38 * UIScale) /
        (2f * Math.Max(1, _frame?.Radius ?? 1) + 1));
    private Vector2 Origin => (Vector2)PixelSize / 2 + _drag;
    private Vector2 Center => _focusIndex >= 0 && _motion.Moving && (_panning || _frame is { Inspecting: false })
        ? _motion[_focusIndex].Position
        : new Vector2(_frame!.X, _frame.Y);

    public TraceFrame? Frame
    {
        get => _frame;
        set
        {
            if (value == null || _frame == null || !ReferenceEquals(value.Markers, _frame.Markers))
            {
                _focusIndex = -1;
                SetCombat(value);
                if (value is { Selected: > 0 })
                {
                    _focusIndex = Array.FindIndex(value.Markers, m => m.Id == value.Selected);
                    if (_focusIndex < 0 && value.Focus > 0 && value.Focus != value.Selected)
                        _focusIndex = Array.FindIndex(value.Markers, m => m.Id == value.Focus);
                }
            }
            SetEffects(_frame, value);
            if (!_panning || value == null || !ReferenceEquals(_frame?.Markers, value.Markers))
                _motion.SetFrame(_frame, value);
            _frame = value;
            if (value != null && _cursor is { } cursor && _down == null) UpdateHover(cursor);
            _radius = value?.Radius ?? 0;
            if (value is not { CanDrive: true })
                ClearDrag();
        }
    }

    public event Action<int>? Selected;
    public event Action<TraceAction>? PanState;
    public event Action<float, float>? Centered;
    public event Action<int>? Zoom;

    public TraceMap()
    {
        _font = new VectorFont(IoCManager.Resolve<IResourceCache>()
            .GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        RectClipContent = true;
        MouseFilter = MouseFilterMode.Stop;
        HorizontalExpand = VerticalExpand = true;
        MinHeight = 180;
    }

    private Vector2 World(Vector2 point) =>
        Center + (point - Origin) * Flip / Scale;

    private static bool IsPerson(TraceShape shape) =>
        shape is TraceShape.Person or TraceShape.Body or TraceShape.Ghost or TraceShape.Npc;

    private static string TypeName(TraceMarker marker) => marker.Shape switch
    {
        TraceShape.Person => "Игрок",
        TraceShape.Body => "Тело",
        TraceShape.Ghost => "Призрак",
        TraceShape.Npc => "Существо",
        TraceShape.Grid => "Грид",
        TraceShape.Window => "Окно",
        TraceShape.Wall => "Стена",
        TraceShape.Door => (DoorState)marker.Count == DoorState.Open ? "Открытая дверь" : "Дверь",
        TraceShape.Item when marker.Count > 1 => $"Предмет ×{marker.Count}",
        TraceShape.Item => "Предмет",
        TraceShape.Equipment => "Устройство",
        _ => "Объект"
    };

    private static string Caption(TraceMarker marker)
    {
        var name = marker.Name.Replace('\r', ' ').Replace('\n', ' ');
        return (name.Length > 25 ? name[..24] + "…" : name) + $"  #{marker.Id}";
    }

    private void HitTestMarkers(Vector2 point)
    {
        _hits.Clear();
        if (_frame == null)
            return;
        var pos = World(point);
        var distance = Math.Max(.48f, 6 * UIScale / Scale);
        var min = distance * distance;
        for (var i = 0; i < _frame.Markers.Length; i++)
        {
            var m = _frame.Markers[i];
            if (m.Id == 0 || m.Shape == TraceShape.Floor)
                continue;
            var d = Vector2.DistanceSquared(pos, _motion[i].Position);
            if (!float.IsFinite(d) || d > min + .025f)
                continue;
            if (d < min - .025f)
                _hits.Clear();
            min = Math.Min(min, d);
            _hits.Add(m);
        }
        if (_hits.Count > 1)
            _hits.Sort((a, b) =>
            {
                var priority = IsPerson(b.Shape).CompareTo(IsPerson(a.Shape));
                return priority == 0 ? a.Id.CompareTo(b.Id) : priority;
            });
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick || _frame is not { CanDrive: true })
            return;
        _down = args.RelativePixelPosition;
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_frame == null)
            return;
        Vector2 cursor = args.RelativePixelPosition;
        if (_down is { } start)
        {
            var delta = cursor - start;
            if (!_panning && delta.LengthSquared() >= 16 * UIScale * UIScale)
            {
                _panning = true;
                PanState?.Invoke(TraceAction.BeginPan);
            }
            if (_panning)
                _drag = delta;
            _cursor = null;
            _hover = 0;
            ToolTip = null;
            args.Handle();
            return;
        }
        _cursor = cursor;
        UpdateHover(cursor);
    }

    private void UpdateHover(Vector2 cursor, bool stationary = false)
    {
        var oldCount = _hits.Count;
        HitTestMarkers(cursor);
        if (stationary && oldCount == _hits.Count && _hover == (_hits.Count > 0 ? _hits[0].Id : 0)) return;
        var world = World(cursor);
        _hover = _hits.Count > 0 ? _hits[0].Id : 0;
        if (_hits.Count == 0)
        {
            ToolTip = $"X {world.X:0.0}  Y {world.Y:0.0}";
            return;
        }
        var health = IsBody(_hits[0]) && !_frame!.Preview
            ? "\n" + TraceCombat.Health(_frame.Vitals.GetValueOrDefault(_hover)) + DamageText(_hover) : "";
        ToolTip = $"{TypeName(_hits[0])} · {Caption(_hits[0])}{health}\nX {world.X:0.0}  Y {world.Y:0.0}" +
                  (_hits.Count > 1 ? $"\nОбъектов в точке — {_hits.Count}. Повторный клик меняет выбор." : "");
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick || _down == null || _frame is not { CanDrive: true } frame)
            return;
        var drag = _panning;
        var center = World((Vector2)PixelSize / 2);
        ClearDrag();
        args.Handle();
        if (drag)
        {
            Centered?.Invoke(center.X, center.Y);
            return;
        }
        if (!HasPoint(args.RelativePosition))
            return;
        HitTestMarkers(args.RelativePixelPosition);
        if (_hits.Count > 0)
        {
            if (frame.Inspecting && _hits.Exists(m => m.Id == frame.Selected || m.Id == frame.Focus))
            {
                Selected?.Invoke(frame.Selected);
                return;
            }
            var current = _hits.FindIndex(m => m.Id == frame.Selected);
            Selected?.Invoke(_hits[(current + 1) % _hits.Count].Id);
            return;
        }
        if (frame.Selected == 0)
        {
            var p = World(args.RelativePixelPosition);
            Centered?.Invoke(p.X, p.Y);
        }
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (args.Delta.Y == 0 || _frame is not { CanDrive: true } || _down != null)
            return;
        var next = Math.Clamp((int)MathF.Round(_radius * (args.Delta.Y > 0 ? .8f : 1.25f)), 4, 100);
        if (_radius != next)
        {
            _radius = next;
            Zoom?.Invoke(next);
        }
        args.Handle();
    }

    private void ClearDrag()
    {
        _down = null;
        _panning = false;
        _drag = Vector2.Zero;
    }

    protected override void ControlFocusExited()
    {
        base.ControlFocusExited();
        if (_panning) PanState?.Invoke(TraceAction.CancelPan);
        ClearDrag();
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _cursor = null;
        _hover = 0;
    }

    protected override void FrameUpdate(Robust.Shared.Timing.FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_panning || _frame is not { Playing: true } frame) return;
        _effectTime = Math.Min(frame.At + (frame.At == frame.End ? 1500 : 0), _effectTime + args.DeltaSeconds * 1000);
        if (!_motion.Moving) return;
        _motion.Advance(args.DeltaSeconds);
        if (_cursor is { } cursor && _down == null) UpdateHover(cursor, stationary: true);
    }

    protected override void Draw(DrawingHandleScreen h)
    {
        h.DrawRect(PixelSizeBox, Sea);
        if (_frame is not { } f || PixelWidth <= 0 || PixelHeight <= 0)
            return;

        var scale = Scale;
        var origin = Origin;
        var center = Center;
        Vector2 Screen(float x, float y) => origin + (new Vector2(x, y) - center) * Flip * scale;
        var half = f.Radius * scale;
        var step = scale >= 25 * UIScale ? 1 : scale >= 6 * UIScale ? 5 : 10;
        var tint = Muted.WithAlpha(.13f);
        var dx = MathF.IEEERemainder(center.X, step);
        var dy = MathF.IEEERemainder(center.Y, step);
        for (var i = -f.Radius / step - 1; i <= f.Radius / step + 1; i++)
        {
            var delta = (i * step - dx) * scale;
            if (MathF.Abs(delta) <= half)
                h.DrawLine(origin + new Vector2(delta, -half), origin + new Vector2(delta, half), tint);
            delta = (i * step - dy) * scale;
            if (MathF.Abs(delta) <= half)
                h.DrawLine(origin + new Vector2(-half, -delta), origin + new Vector2(half, -delta), tint);
        }
        h.DrawRect(UIBox2.FromDimensions(origin - new Vector2(half), new Vector2(2 * half)), Muted.WithAlpha(.35f), false);
        _labels.Clear();
        var focus = _focusIndex;
        var hover = -1;
        Vector2 Marker(int i) => origin + (_motion[i].Position - center) * Flip * scale;
        for (var i = 0; i < f.Markers.Length; i++)
        {
            var m = f.Markers[i];
            if (m.Id != 0 && m.Id == _hover) hover = i;
            if (m.Shape != TraceShape.Floor)
                continue;
            var angle = _motion[i].Angle;
            var right = new Vector2(MathF.Cos(angle), -MathF.Sin(angle)) * (scale * .5f);
            var down = new Vector2(-right.Y, right.X);
            var p = Marker(i);
            _tiles.Add(p - right - down); _tiles.Add(p + right - down); _tiles.Add(p + right + down);
            _tiles.Add(p - right - down); _tiles.Add(p + right + down); _tiles.Add(p - right + down);
            if (_tiles.Count >= 768)
                FlushTiles(h);
        }
        FlushTiles(h);
        for (var i = 0; i < f.Markers.Length; i++)
        {
            var m = f.Markers[i];
            if (m.Shape == TraceShape.Floor || IsPerson(m.Shape))
                continue;
            DrawObject(h, m, Marker(i), scale, _motion[i].Angle);
        }
        foreach (var e in f.Scene)
        {
            var window = e.Kind is TraceKind.Shot or TraceKind.FlightSegment or TraceKind.Ray or TraceKind.Reflect
                or TraceKind.Damage ? 10000 : 5000;
            if (e.Map != f.Map || e.Map == 0 || e.Time > f.At || e.Time < f.At - window)
                continue;
            var a = Screen(e.X, e.Y);
            var b = Screen(e.EndX, e.EndY);
            if (float.IsFinite(a.X) && float.IsFinite(a.Y) && float.IsFinite(b.X) && float.IsFinite(b.Y))
                DrawEvent(h, e, a, b, f);
        }
        for (var i = 0; i < f.Markers.Length; i++)
            if (IsPerson(f.Markers[i].Shape))
                DrawPerson(h, f.Markers[i], Marker(i), scale, _motion[i].Angle);
        DrawItems(h, origin, center, scale);
        DrawHealth(h, f, origin, center, scale);
        if (focus >= 0)
        {
            var p = Marker(focus);
            h.DrawCircle(p, Math.Max(8 * UIScale, .6f * scale), Crosshair, false);
            if (f.Preview || !IsBody(f.Markers[focus]))
                DrawLabel(h, p, f.Markers[focus], Crosshair, true);
        }
        if (hover >= 0 && hover != focus)
        {
            var p = Marker(hover);
            h.DrawCircle(p, Math.Max(7 * UIScale, .5f * scale), Color.White, false);
            if (f.Preview || !IsBody(f.Markers[hover]))
                DrawLabel(h, p, f.Markers[hover], Color.White, false);
        }
        DrawSpeech(h, origin, center, scale);
        for (var i = 0; i < f.Markers.Length; i++)
        {
            var m = f.Markers[i];
            if (_labels.Count >= 14) break;
            if (i == focus || i == hover || !f.Preview && IsBody(m) || m.Shape != TraceShape.Grid && (m.Shape != TraceShape.Person || scale < 9 * UIScale))
                continue;
            DrawLabel(h, Marker(i), m, m.Shape == TraceShape.Grid ? Amber : People, false);
        }
        var view = World((Vector2)PixelSize / 2);
        h.DrawString(_font, new Vector2(7, 2) * UIScale,
            $"Карта {f.Map}    X {view.X:0.0}    Y {view.Y:0.0}    Шаг {step} м" + (_motion.Moving ? "    ≈ Движение сглажено" : ""), UIScale, Muted);
        var footer = (PixelHeight - 19 * UIScale);
        var x = 8 * UIScale;
        Key(h, ref x, footer, People, "Игрок");
        Key(h, ref x, footer, Amber, "Выстрел");
        Key(h, ref x, footer, Ghost, "Отражение");
        Key(h, ref x, footer, Hit, "Урон за 10 с");
    }

    private void FlushTiles(DrawingHandleScreen h)
    {
        if (_tiles.Count == 0) return;
        h.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _tiles, Tile);
        _tiles.Clear();
    }

    private void Key(DrawingHandleScreen h, ref float x, float y, Color colour, string text)
    {
        var width = h.GetDimensions(_font, text, UIScale).X;
        if (x + width + 15 * UIScale > PixelWidth) return;
        h.DrawCircle(new Vector2(x, y + 9 * UIScale), 3 * UIScale, colour);
        h.DrawString(_font, new Vector2(x + 7 * UIScale, y), text, UIScale, Muted);
        x += width + 23 * UIScale;
    }

    private void DrawObject(DrawingHandleScreen h, TraceMarker m, Vector2 p, float s, float angle)
    {
        var right = new Vector2(MathF.Cos(angle), -MathF.Sin(angle));
        var down = new Vector2(-right.Y, right.X);
        switch (m.Shape)
        {
            case TraceShape.Grid:
                h.DrawCircle(p, 5 * UIScale, Amber, false);
                h.DrawLine(p, p - down * (10 * UIScale), Amber);
                break;
            case TraceShape.Wall:
                Quad(h, p, right * (.49f * s), down * (.49f * s), Wall);
                break;
            case TraceShape.Window:
                Quad(h, p, right * (.49f * s), down * (.38f * s), Glass.WithAlpha(.48f));
                h.DrawLine(p - right * (.5f * s), p + right * (.5f * s), Glass);
                break;
            case TraceShape.Door:
                if ((DoorState)m.Count == DoorState.Open)
                {
                    Quad(h, p - right * (.41f * s), right * (.09f * s), down * (.34f * s), People);
                    Quad(h, p + right * (.41f * s), right * (.09f * s), down * (.34f * s), People);
                }
                else
                    Quad(h, p, right * (.49f * s), down * (.17f * s), Amber);
                break;
            case TraceShape.Item:
                var r = Math.Clamp(.16f * s, 1.4f * UIScale, 4 * UIScale);
                Quad(h, p, new Vector2(r, r) * .75f, new Vector2(r, -r) * .75f, Amber);
                break;
            case TraceShape.Equipment:
                var size = Math.Clamp(.34f * s, 1.5f * UIScale, 10 * UIScale);
                Quad(h, p, right * size, down * size, Prop);
                if (size > 3 * UIScale)
                    Quad(h, p - down * (size * .15f), right * (.7f * size), down * (.5f * size), Sea);
                break;
            default:
                Quad(h, p, right * (.32f * s), down * (.32f * s), Wall.WithAlpha(.6f));
                break;
        }
    }

    private void Quad(DrawingHandleScreen h, Vector2 p, Vector2 right, Vector2 down, Color color)
    {
        _quad[0] = p - right - down; _quad[1] = p + right - down;
        _quad[2] = p + right + down; _quad[3] = p - right + down;
        h.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, _quad, color);
    }

    private void DrawPerson(DrawingHandleScreen h, TraceMarker m, Vector2 p, float scale, float angle)
    {
        var r = Math.Clamp(.34f * scale, 3 * UIScale, 11 * UIScale);
        var colour = m.Shape switch
        {
            TraceShape.Ghost => Ghost,
            TraceShape.Body => Muted,
            TraceShape.Npc => Glass,
            _ => People
        };
        var facing = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
        h.DrawCircle(p, r + UIScale, Sea);
        h.DrawCircle(p, r, colour, m.Shape != TraceShape.Ghost);
        h.DrawLine(p + facing * (r * .35f), p + facing * r, Sea);
        h.DrawLine(p + facing * r, p + facing * (r + 4 * UIScale), colour);
    }

    private void DrawEvent(DrawingHandleScreen h, TraceRow row, Vector2 a, Vector2 b, TraceFrame frame)
    {
        var alpha = Math.Clamp(1 - (frame.At - row.Time) / 6500f, .3f, 1f);
        switch (row.Kind)
        {
            case TraceKind.Move:
                h.DrawLine(a, b, (frame.Selected == row.Subject ? Crosshair : People).WithAlpha(alpha));
                break;
            case TraceKind.Shot:
                // Aim is not proof of travel. Bound the dashed primitive even for extreme coordinates.
                var aim = b - a;
                if (aim.LengthSquared() > 1)
                    h.DrawDottedLine(a, a + Vector2.Normalize(aim) * Math.Min(aim.Length(), PixelWidth + PixelHeight),
                        Amber.WithAlpha(.6f * alpha), dashSize: 4 * UIScale, gapSize: 4 * UIScale);
                break;
            case TraceKind.FlightSegment:
            case TraceKind.Ray:
                DrawArrow(h, a, b, (Combat.Returns.Contains(row) ? Ghost : Amber).WithAlpha(alpha));
                break;
            case TraceKind.Projectile:
            case TraceKind.Turn:
                // End is one second's velocity vector. Draw a direction arrow, never a fictional hit.
                var delta = b - a;
                if (delta.LengthSquared() <= .001f) break;
                var unit = Vector2.Normalize(delta);
                var tip = a + unit * (17 * UIScale);
                var wing = new Vector2(-unit.Y, unit.X) * (3 * UIScale);
                var tail = tip - unit * (5 * UIScale);
                h.DrawLine(a, tip, Amber.WithAlpha(alpha));
                h.DrawLine(tip, tail + wing, Amber.WithAlpha(alpha));
                h.DrawLine(tip, tail - wing, Amber.WithAlpha(alpha));
                break;
            case TraceKind.Damage:
            case TraceKind.Impact:
            case TraceKind.Pierce:
            case TraceKind.BlastHit:
                var slash = new Vector2(4, 4) * UIScale;
                var contact = (row.Kind is TraceKind.Damage or TraceKind.BlastHit ? Hit : Amber).WithAlpha(alpha);
                h.DrawLine(a - slash, a + slash, contact);
                h.DrawLine(a - slash * Flip, a + slash * Flip, contact);
                break;
            case TraceKind.Reflect:
            case TraceKind.Explosion:
                h.DrawCircle(a, (row.Kind == TraceKind.Explosion ? 12 : 6) * UIScale,
                    (row.Kind == TraceKind.Reflect ? Ghost : Hit).WithAlpha(alpha), false);
                break;
        }
    }

    private void DrawLabel(DrawingHandleScreen h, Vector2 pos, TraceMarker m, Color color, bool force)
    {
        var caption = Caption(m);
        var size = h.GetDimensions(_font, caption, UIScale) + new Vector2(8, 3) * UIScale;
        var start = pos - new Vector2(size.X * .5f, size.Y + Math.Max(10 * UIScale, .62f * Scale));
        if (start.Y < 20 * UIScale) start.Y = pos.Y + 10 * UIScale;
        start.X = Math.Clamp(start.X, 0, Math.Max(0, PixelWidth - size.X));
        var area = UIBox2.FromDimensions(start, size);
        if (!force)
        {
            foreach (var previous in _labels)
                if (previous.Intersects(area)) return;
        }
        _labels.Add(area);
        h.DrawRect(area, Sea.WithAlpha(.9f));
        h.DrawString(_font, start + new Vector2(4, 1) * UIScale, caption, UIScale, color);
    }
}
