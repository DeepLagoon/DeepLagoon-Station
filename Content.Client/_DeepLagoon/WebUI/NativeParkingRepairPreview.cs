using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Controls;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._DeepLagoon.WebUI;

internal sealed record ParkingDamage(string Id, string Name, string Kind, Vector2i Cell, string FloorId)
{
    public string Coordinates => $"{Cell.X}, {Cell.Y}";
    public static ParkingDamage Read(NativeUiData part) => new(part.String("id"), part.String("name"),
        part.String("kind"), new Vector2(part.Float("x"), part.Float("y")).Floored(), part.String("floorId"));
}

/// <summary>One hit target per tile, even for several overlapping blueprint layers.</summary>
internal sealed class NativeParkingRepairPreview : MapGridControl
{
    internal sealed class View
    {
        public Vector2 Offset;
        public float Zoom = 1;
    }

    private readonly record struct Shape(Vector2 Position, float Rotation, string Geometry);
    private readonly Shape[] _current;
    private readonly Dictionary<Vector2i, ParkingDamage[]> _cells;
    private readonly HashSet<string> _chosen;
    private readonly Vector2 _center;
    private readonly Vector2 _extent;
    private float _fit;
    private readonly View _view;
    private Vector2i? _hovered;
    public Vector2i? Highlight;
    public event Action<Vector2i?>? Hover;
    public event Action<Vector2i>? Pick;
    protected override bool Draggable { get; set; } = true;

    public static readonly Color Missing = Color.FromHex("#FF867D");
    public static readonly Color Partial = Color.FromHex("#FFD177");
    public static readonly Color Selected = Color.FromHex("#65E4BC");
    private static readonly Color Deck = Color.FromHex("#394D5C");
    private static readonly Color Fittings = Color.FromHex("#8CA4B4");
    private static readonly Color Grid = Color.FromHex("#1B2B38");
    private static readonly Vector2 Flip = new(1, -1);

    public NativeParkingRepairPreview(NativeUiData data, Dictionary<Vector2i, ParkingDamage[]> cells,
        HashSet<string> chosen, View view) : base(1, 4096, 48)
    {
        _cells = cells;
        _chosen = chosen;
        _view = view;
        SetSize = new Vector2(float.NaN, 300);
        MinHeight = 300;
        HorizontalExpand = true;
        FitViewport = true;
        _current = data.Array("current").Select(p => new Shape(new Vector2(p.Float("x"), p.Float("y")),
                p.Float("rotation"), p.String("geometry")))
            .OrderBy(p => p.Geometry == "floor" ? 0 : 1).ToArray();
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        foreach (var point in _current.Select(s => s.Position).Concat(cells.Keys.Select(CenterOf)))
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        if (!float.IsFinite(min.X))
            min = max = Vector2.Zero;
        _center = (min + max) / 2;
        _extent = max - min + new Vector2(3);
        Offset = view.Offset;
    }

    protected override void Resized()
    {
        base.Resized();
        if (PixelSize.X <= 0 || PixelSize.Y <= 0) return;
        var zoom = _fit > 0 ? _fit / WorldRange : _view.Zoom;
        _fit = Math.Max(2, ScaledMinimapRadius * Math.Max(_extent.X / PixelSize.X, _extent.Y / PixelSize.Y));
        WorldMinRange = Math.Max(1f, _fit / 24);
        WorldMaxRange = _fit;
        WorldRange = ActualRadarRange = Math.Clamp(_fit / zoom, WorldMinRange, _fit);
    }

    private static Vector2 CenterOf(Vector2i cell) => (Vector2) cell + new Vector2(.5f);
    private Vector2 Screen(Vector2 point) => ScalePosition((point - _center - Offset) * Flip);

    public void ResetView()
    {
        Offset = Vector2.Zero;
        WorldRange = ActualRadarRange = _fit;
    }

    private Vector2i? Hit(Vector2 pixel)
    {
        if (MinimapScale <= 0) return null;
        var cell = (InverseMapPosition(pixel) + _center).Floored();
        return _cells.ContainsKey(cell) ? cell : null;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (!_draggin && args.Function == EngineKeyFunctions.UIClick && Hit(args.RelativePixelPosition) is { } cell)
        {
            Pick?.Invoke(cell);
            args.Handle();
        }
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        if (MinimapScale <= 0) return;
        var before = InverseMapPosition(args.RelativePixelPosition);
        base.MouseWheel(args);
        WorldRange = ActualRadarRange;
        Offset = WorldRange >= _fit ? Vector2.Zero : Offset + before - InverseMapPosition(args.RelativePixelPosition);
        SetHover(Hit(args.RelativePixelPosition));
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        SetHover(_draggin ? null : Hit(args.RelativePixelPosition));
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        SetHover(null);
    }

    private void SetHover(Vector2i? cell)
    {
        if (_hovered == cell) return;
        _hovered = cell;
        Hover?.Invoke(cell);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, Color.FromHex("#101923"));
        for (var x = 0; x < PixelSize.X; x += 24)
            handle.DrawLine(new Vector2(x, 0), new Vector2(x, PixelSize.Y), Grid);
        for (var y = 0; y < PixelSize.Y; y += 24)
            handle.DrawLine(new Vector2(0, y), new Vector2(PixelSize.X, y), Grid);

        var scale = MinimapScale;
        var previous = handle.GetTransform();
        var bounds = UIBox2.FromDimensions(new Vector2(-scale / 2), new Vector2(scale));
        foreach (var part in _current)
        {
            var position = Screen(part.Position);
            if (position.X < -scale || position.Y < -scale || position.X > PixelSize.X + scale || position.Y > PixelSize.Y + scale)
                continue;
            handle.SetTransform(Matrix3x2.CreateRotation(-part.Rotation) * Matrix3x2.CreateTranslation(position) * previous);
            if (part.Geometry == "floor") handle.DrawRect(bounds, Deck);
            else if (part.Geometry is "wall" or "door")
            {
                var inset = part.Geometry == "door" ? .16f * scale : .03f * scale;
                var box = new UIBox2(bounds.Left + inset, bounds.Top + inset, bounds.Right - inset, bounds.Bottom - inset);
                handle.DrawRect(box, Fittings, false);
                handle.DrawLine(new Vector2(part.Geometry == "door" ? 0 : box.Left, box.Top),
                    new Vector2(part.Geometry == "door" ? 0 : box.Right, box.Bottom), Fittings);
            }
            else handle.DrawRect(UIBox2.FromDimensions(new Vector2(-scale * .22f), new Vector2(scale * .44f)), Fittings);
        }
        handle.SetTransform(previous);
        foreach (var (cell, parts) in _cells)
        {
            var pos = Screen(CenterOf(cell));
            var count = 0;
            foreach (var part in parts)
                if (_chosen.Contains(part.Id)) count++;
            var color = count == 0 ? Missing : count == parts.Length ? Selected : Partial;
            var box = UIBox2.FromDimensions(pos - new Vector2(scale / 2), new Vector2(scale));
            handle.DrawRect(box, color.WithAlpha(.3f));
            handle.DrawRect(box, color, false);
            var d = scale * .24f;
            if (count == 0)
            {
                handle.DrawLine(pos - new Vector2(d), pos + new Vector2(d), color);
                handle.DrawLine(pos - new Vector2(d, -d), pos + new Vector2(d, -d), color);
            }
            else if (count == parts.Length)
            {
                var bend = pos + new Vector2(-d / 4, d);
                handle.DrawLine(pos - new Vector2(d, 0), bend, color);
                handle.DrawLine(bend, pos + new Vector2(d, -d), color);
            }
            else handle.DrawLine(pos - new Vector2(d, 0), pos + new Vector2(d, 0), color);
            if (parts.Length > 1 && scale >= 8)
                handle.DrawCircle(pos + new Vector2(.34f, -.34f) * scale, scale * .09f, Color.White);
        }
        if (Highlight is { } hot)
        {
            var box = UIBox2.FromDimensions(Screen(CenterOf(hot)) - new Vector2(scale / 2 + 1), new Vector2(scale + 2));
            handle.DrawRect(box, Color.White.WithAlpha(.16f));
            handle.DrawRect(box, Color.White, false);
        }
    }

    protected override void ExitedTree()
    {
        _view.Offset = Offset;
        if (_fit > 0) _view.Zoom = _fit / ActualRadarRange;
        base.ExitedTree();
    }
}
