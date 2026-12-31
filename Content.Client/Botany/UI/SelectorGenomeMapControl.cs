using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using System.Numerics;
using System.Text;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Client.Botany.UI;

public enum SelectorMapNodeKind : byte
{
    Root, Minor, Major, Keystone, Transition, Unique
}

/// <summary>Optional presentation category, assigned by the caller, not by a game-effect lookup here.</summary>
public enum SelectorMapGlyph : byte
{
    Default, Yield, Potency, Time, Cycle, Chemistry, Water, Shield, Seed, Storage, Life
}

/// <summary>Presentation only: the caller supplies the localized name and authoritative map position.</summary>
public sealed record SelectorMapNode(string Id, SelectorMapNodeKind Kind, Vector2 Position, string Label,
    SelectorMapGlyph Glyph = SelectorMapGlyph.Default, string Description = "", string SearchAliases = "");

/// <summary>Undirected graph edge. Neither this type nor the control determines reachability.</summary>
public readonly record struct SelectorMapEdge(string From, string To)
{
    internal SelectorMapEdge Canonical => string.CompareOrdinal(From, To) <= 0 ? this : new(To, From);
}

/// <summary>Native, clipped, pannable genetic graph, matching the plant analyzer terminal.</summary>
public sealed class SelectorGenomeMapControl : Control
{
    private static readonly Color Background = Color.FromHex("#0D181F");
    private static readonly Color Grid = Color.FromHex("#14272F");
    private static readonly Color MajorGrid = Color.FromHex("#203640");
    private static readonly Color Border = Color.FromHex("#3B5360");
    private static readonly Color Line = Color.FromHex("#385460");
    private static readonly Color Minor = Color.FromHex("#92AFB3");
    private static readonly Color Major = Color.FromHex("#92B7A7");
    private static readonly Color Key = Color.FromHex("#D9AA67");
    private static readonly Color Unique = Color.FromHex("#F2BB67");
    private static readonly Color Mutation = Color.FromHex("#C5A6DE");
    private static readonly Color Active = Color.FromHex("#ADE5CE");
    private static readonly Color Planned = Color.FromHex("#8ED4E6");
    private static readonly Color PurchasePending = Color.FromHex("#B3E9F8");
    private static readonly Color PurchaseConfirmed = Color.FromHex("#B8FFD0");
    private static readonly Color Hover = Color.FromHex("#F2FFF5");
    private static readonly Color DefaultFill = Color.FromHex("#172B34");
    private static readonly Color KeyFill = Color.FromHex("#403525");
    private static readonly Color MutationFill = Color.FromHex("#30283F");
    private static readonly Color ActiveFill = Color.FromHex("#285844");
    private static readonly Color PlannedFill = Color.FromHex("#29444D");
    private static readonly Color Text = Color.FromHex("#D7E8E2");
    private static readonly Color SearchAccent = Color.FromHex("#FFF09E");
    // DrawPrimitives copies/consumes these vertices during the call. Reuse managed
    // buffers so sandboxed IL remains verifiable without per-frame polygon allocations.
    private readonly Vector2[] _shapeVertices = new Vector2[8];
    private readonly Vector2[] _quadVertices = new Vector2[4];
    private readonly Dictionary<string, SelectorMapNode> _nodes = new(StringComparer.Ordinal);
    private SelectorMapNode[] _drawOrder = [];
    private readonly List<SelectorMapEdge> _edges = new();
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _plan = new(StringComparer.Ordinal);
    private readonly HashSet<string> _searchMatches = new(StringComparer.Ordinal);
    private string _searchQuery = "";
    public bool IsSearching => !SelectorGenomeSearch.IsBlank(_searchQuery);
    public int SearchMatchCount => IsSearching ? _searchMatches.Count : _nodes.Count;
    private readonly HashSet<SelectorMapEdge> _planEdges = new();
    private readonly record struct LabelView(Vector2i Pixels, float Scale, Vector2 Pan, float Zoom,
        int MapVersion, int SelectionVersion, string? Hover, string Query);
    private readonly record struct VisibleNode(SelectorMapNode Node, Vector2 Position, float Radius);
    private readonly record struct PlacedLabel(SelectorMapNode Node, UIBox2 Bounds, Font Font, float FontScale,
        float Padding, Vector2 Position, float Gap, int Anchor);
    private LabelView? _labelView;
    private int _selectionVersion;
    private readonly List<VisibleNode> _visibleNodes = [];
    private readonly List<PlacedLabel> _placedLabels = [];
    private readonly List<UIBox2> _labelBounds = new();
    private readonly List<UIBox2> _nodeLabelObstacles = new();
    private readonly List<(Vector2 A, Vector2 B)> _labelEdgeSegments = new();
    private readonly Font _label;
    private readonly Font _emphasisLabel;
    private readonly SelectorMapClickGesture _clickGesture = new();
    private readonly SelectorPurchaseAnimation _purchaseAnimation = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Vector2 _center;
    private Vector2 _size = new(200);
    private Vector2 _pan;
    private float _zoom = 1f;
    private (Vector2 Start, Vector2 Last, string? Node, bool Moved)? _drag;
    private string? _hovered;
    private string? _focusedUnique;
    private int _mapRevision;
    private const float DragThreshold = 5f;

    // V5.1's double-click interval; independent of any plan calculation.
    public const double DoubleClickSeconds = .45;
    public string? HoveredNode => _hovered;

    /// <summary>Emits only hover changes; null means that no node is under the pointer.</summary>
    public event Action<string?>? NodeHovered;

    /// <summary>A completed click selects contextual details. Null means blank map space.</summary>
    public event Action<string?>? NodeClicked;

    public void SetFocusedNode(string? id)
    {
        if (id != null && (!_nodes.TryGetValue(id, out var node) || node.Kind != SelectorMapNodeKind.Unique))
            id = null;
        if (_focusedUnique == id)
            return;
        _focusedUnique = id;
        unchecked { _selectionVersion++; }
    }

    /// <summary>
    /// Immediately toggle the LOCAL plan. If wasPlanned is true, the returned Action
    /// must restore the exact previous plan, including edges, costs and selected route.
    /// Return null only if the click did not remove a planned node, or if it added one.
    /// Never spend mutagen or send network requests here.
    /// </summary>
    public Func<string, bool, Action?>? TogglePlan { get; set; }

    /// <summary>Request confirmation of ONLY this node's path, after any temporary removal has been reverted.</summary>
    public event Action<string>? NodeDoubleClicked;

    public SelectorGenomeMapControl()
    {
        var resources = IoCManager.Resolve<IResourceCache>();
        _label = new VectorFont(resources.GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Regular.ttf"), 11);
        _emphasisLabel = new VectorFont(resources.GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Bold.ttf"), 11);
        HorizontalExpand = VerticalExpand = true;
        MinHeight = 250;
        MinWidth = 250;
        RectClipContent = true;
        MouseFilter = MouseFilterMode.Stop;
        DefaultCursorShape = CursorShape.Move;
    }

    /// <summary>Converts a map generator's clockwise, screen-oriented angle/radius to presentation coordinates.</summary>
    public static Vector2 FromPolar(int angleTenths, int radius)
    {
        var angle = angleTenths * MathF.PI / 1800f;
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
    }

    /// <summary>Replace only when the map identity changes, not when toggling a plan.</summary>
    public void SetMap(IEnumerable<SelectorMapNode> nodes, IEnumerable<SelectorMapEdge> edges)
    {
        // Validate before replacing the current display. No topology is generated here.
        var newNodes = new Dictionary<string, SelectorMapNode>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            if (string.IsNullOrEmpty(n.Id) || !float.IsFinite(n.Position.X) || !float.IsFinite(n.Position.Y)
                || MathF.Abs(n.Position.X) > 1e6f || MathF.Abs(n.Position.Y) > 1e6f
                || !newNodes.TryAdd(n.Id, n))
                throw new ArgumentException("Invalid or duplicate map node.", nameof(nodes));
        }

        var newEdges = new HashSet<SelectorMapEdge>();
        foreach (var edge in edges)
        {
            if (edge.From == edge.To || !newNodes.TryGetValue(edge.From, out var from) ||
                !newNodes.TryGetValue(edge.To, out var to) ||
                from.Kind == SelectorMapNodeKind.Unique || to.Kind == SelectorMapNodeKind.Unique)
                throw new ArgumentException("Invalid map edge.", nameof(edges));
            newEdges.Add(edge.Canonical);
        }

        CancelPurchase();
        _nodes.Clear();
        _focusedUnique = null;
        foreach (var pair in newNodes)
            _nodes.Add(pair.Key, pair.Value);
        _edges.Clear();
        _edges.AddRange(newEdges.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal));
        _drawOrder = _nodes.Values.OrderBy(n => n.Kind).ThenBy(n => n.Id, StringComparer.Ordinal).ToArray();
        _active.Clear();
        _plan.Clear();
        _planEdges.Clear();
        unchecked { _mapRevision++; }
        _clickGesture.Clear();

        if (_nodes.Count == 0)
        {
            _center = Vector2.Zero;
            _size = new Vector2(200);
        }
        else
        {
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            foreach (var n in _drawOrder)
            {
                min = Vector2.Min(min, n.Position);
                max = Vector2.Max(max, n.Position);
            }
            _center = (min + max) / 2;
            _size = Vector2.Max(max - min + new Vector2(160), new Vector2(200));
        }
        RebuildSearch();
        ResetView();
    }

    /// <summary>Highlight a local result set; the map topology, gesture, viewport and selection stay untouched.</summary>
    public void SetSearch(string query)
    {
        if (_searchQuery == query)
            return;
        _searchQuery = query;
        RebuildSearch();
    }

    private void RebuildSearch()
    {
        _searchMatches.Clear();
        if (!IsSearching)
            return;
        foreach (var node in _drawOrder)
            if (SelectorGenomeSearch.Matches(_searchQuery, node.Label, node.Description, node.SearchAliases))
                _searchMatches.Add(node.Id);
    }

    private bool SearchMatch(string id) => IsSearching && _searchMatches.Contains(id);

    private Color NodeColor(string id, Color color)
    {
        if (!IsSearching || SearchMatch(id) || id == _hovered)
            return color;
        // Never dim the route edges; keep chosen/studied nodes recognisable as well.
        return Color.InterpolateBetween(Background, color, _plan.Contains(id) || IsStudied(id) || id == _focusedUnique ? .65f : .32f);
    }

    /// <summary>The externally calculated studied nodes, planned nodes and highlighted connections.</summary>
    public void SetSelection(IEnumerable<string> studied, IEnumerable<string> planned, IEnumerable<SelectorMapEdge> planEdges)
    {
        _active.Clear();
        _active.UnionWith(studied);
        unchecked { _selectionVersion++; }
        _purchaseAnimation.ObserveOwned(_active);
        _plan.Clear();
        _plan.UnionWith(planned);
        _planEdges.Clear();
        foreach (var edge in planEdges)
            _planEdges.Add(edge.Canonical);
    }

    /// <summary>Start a local pending pulse only after a real request has been admitted by the controller.
    /// The order is the requested purchase path/plan, not every edge highlighted in the draft.</summary>
    public bool BeginPurchase(IEnumerable<string> ownedBefore, IReadOnlyList<string> orderedPurchase)
    {
        // Stale selection or a transition to a different map must not animate the wrong graph.
        if (!_active.SetEquals(ownedBefore))
        {
            CancelPurchase();
            return false;
        }
        return _purchaseAnimation.Begin(_nodes.Keys, _edges, ownedBefore, orderedPurchase);
    }

    /// <summary>Call only after SetSelection has received the authoritative acquisition.
    /// A partial/mismatched acquisition or old request does not show success.</summary>
    public bool CompletePurchase(IEnumerable<string> newlyOwned) => _purchaseAnimation.Complete(newlyOwned, _active);

    public void CancelPurchase() => _purchaseAnimation.Cancel();

    public void ResetView()
    {
        _pan = Vector2.Zero;
        _zoom = 1;
        _drag = null;
        _clickGesture.Clear();
        SetHovered(null);
    }

    private float Scale
    {
        get
        {
            // Fixed screen-space margin for minimum-size glyphs, hover/search rings.
            var margin = 52 * UIScale;
            var span = Vector2.Max(_size - new Vector2(160), Vector2.One);
            var fit = Math.Min(PixelWidth / _size.X, PixelHeight / _size.Y);
            fit = Math.Min(fit, Math.Min(Math.Max(1f, PixelWidth - margin) / span.X,
                Math.Max(1f, PixelHeight - margin) / span.Y));
            return Math.Max(.0001f, fit) * _zoom;
        }
    }
    private Vector2 Origin => (Vector2) PixelSize / 2 + _pan - _center * Scale;
    private Vector2 Screen(Vector2 point) => Origin + point * Scale;

    private float Radius(SelectorMapNodeKind kind)
    {
        var world = kind switch
        {
            SelectorMapNodeKind.Root => 26,
            SelectorMapNodeKind.Minor => 14,
            SelectorMapNodeKind.Major => 22,
            SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Unique => 36,
            SelectorMapNodeKind.Transition => 32,
            _ => 14
        };
        // At map fit, retain a usable minimum size; deep zoom remains legible.
        var minimum = kind == SelectorMapNodeKind.Minor ? 7.25f : world * .39f;
        return Math.Clamp(world * Scale, minimum * UIScale * Math.Min(1f, _zoom), (world * 1.65f) * UIScale);
    }

    private bool IsStudied(string id) => _active.Contains(id) || _nodes[id].Kind == SelectorMapNodeKind.Root;

    private string? Hit(Vector2 point)
    {
        var best = float.PositiveInfinity;
        string? found = null;
        for (var i = _drawOrder.Length - 1; i >= 0; i--)
        {
            var n = _drawOrder[i];
            var r = Radius(n.Kind) + 3 * UIScale * Math.Min(1f, _zoom);
            var delta = point - Screen(n.Position);
            var distance = delta.LengthSquared() / (r * r);
            if (distance > 1 || distance >= best)
                continue;
            if (n.Kind == SelectorMapNodeKind.Transition && MathF.Abs(delta.X) + MathF.Abs(delta.Y) > r)
                continue;
            best = distance;
            found = n.Id;
        }
        return found;
    }

    private void SetHovered(string? id)
    {
        if (_hovered == id)
            return;
        _hovered = id;
        DefaultCursorShape = id == null ? CursorShape.Move : CursorShape.Hand;
        NodeHovered?.Invoke(id);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;
        var point = args.RelativePixelPosition;
        _drag = (point, point, Hit(point), false);
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        var point = args.RelativePixelPosition;
        if (_drag is { } drag)
        {
            if (drag.Moved || Vector2.DistanceSquared(drag.Start, point) >= MathF.Pow(DragThreshold * UIScale, 2))
            {
                if (!drag.Moved)
                    _clickGesture.Clear();
                _pan += point - drag.Last;
                _drag = (drag.Start, point, drag.Node, true);
                SetHovered(null);
                args.Handle();
                return;
            }
        }
        SetHovered(Hit(point));
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick || _drag is not { } drag)
            return;
        _drag = null;
        args.Handle();
        var point = args.RelativePixelPosition;
        var id = HasPoint(args.RelativePosition) ? Hit(point) : null;
        SetHovered(id);
        if (drag.Moved || Vector2.DistanceSquared(drag.Start, point) >= MathF.Pow(DragThreshold * UIScale, 2)
            || !HasPoint(args.RelativePosition) || id != drag.Node)
        {
            _clickGesture.Clear();
            return;
        }

        NodeClicked?.Invoke(id);
        if (id == null || !_nodes.TryGetValue(id, out var node) || node.Kind == SelectorMapNodeKind.Unique || IsStudied(id))
        {
            _clickGesture.Clear();
            return;
        }

        _clickGesture.Click(id, _plan.Contains(id), _clock.Elapsed.TotalSeconds, point, DoubleClickSeconds,
            10 * UIScale, TogglePlan, NodeDoubleClicked, () => _mapRevision);
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (_drag != null || args.Delta.Y == 0)
            return;
        var point = args.RelativePixelPosition;
        var world = (point - Origin) / Scale;
        var zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, args.Delta.Y), .35f, 8);
        _zoom = zoom;
        _pan += point - Screen(world);
        _clickGesture.Clear();
        SetHovered(Hit(point));
        args.Handle();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        _clickGesture.Expire(_clock.Elapsed.TotalSeconds, DoubleClickSeconds);
        _purchaseAnimation.Advance(args.DeltaSeconds);
    }

    protected override void ControlFocusExited()
    {
        base.ControlFocusExited();
        _drag = null;
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        SetHovered(null);
    }

    protected override void ExitedTree()
    {
        base.ExitedTree();
        CancelPurchase();
        _drag = null;
        _clickGesture.Clear();
        SetHovered(null);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        handle.DrawRect(PixelSizeBox, Background);
        if (PixelWidth <= 0 || PixelHeight <= 0)
            return;
        DrawGrid(handle);

        EnsureLabelLayout();
        foreach (var (a, b) in _labelEdgeSegments)
            handle.DrawLine(a, b, Line);
        for (var i = 0; i < _edges.Count; i++)
        {
            var edge = _edges[i];
            var (a, b) = _labelEdgeSegments[i];
            if (IsStudied(edge.From) && IsStudied(edge.To))
                Stroke(handle, a, b, 2 * UIScale, Active);
            else if (_planEdges.Contains(edge))
                Stroke(handle, a, b, 2.5f * UIScale, Planned);
        }

        DrawPurchaseOverlay(handle);
        foreach (var node in _visibleNodes)
            DrawNode(handle, node.Node, node.Position, node.Radius);
        foreach (var label in _placedLabels)
            PaintLabel(handle, label);
        handle.DrawRect(PixelSizeBox, Border, false);
    }

    // Only the visual geometry is cached: draw and animation always run. An
    // unchanged frame needs no font measurement or node/edge collision search.
    private bool EnsureLabelLayout()
    {
        var view = new LabelView(PixelSize, UIScale, _pan, _zoom, _mapRevision, _selectionVersion, _hovered, _searchQuery);
        if (_labelView == view)
            return false;

        _labelEdgeSegments.Clear();
        foreach (var edge in _edges)
            _labelEdgeSegments.Add((Screen(_nodes[edge.From].Position), Screen(_nodes[edge.To].Position)));
        _visibleNodes.Clear();
        _nodeLabelObstacles.Clear();
        foreach (var node in _drawOrder)
        {
            var p = Screen(node.Position);
            var radius = LabelObstacleRadius(node);
            if (p.X + radius < 0 || p.Y + radius < 0 || p.X - radius > PixelWidth || p.Y - radius > PixelHeight)
                continue;
            _visibleNodes.Add(new(node, p, Radius(node.Kind)));
            var half = new Vector2(radius);
            _nodeLabelObstacles.Add(UIBox2.FromDimensions(p - half, 2 * half));
        }

        _placedLabels.Clear();
        _labelBounds.Clear();
        // Important nodes get labels first. Avoid covering every node with text at low zoom.
        if (_hovered != null && _nodes.TryGetValue(_hovered, out var hoveredNode))
            PlaceLabel(hoveredNode);
        // Match labels have priority over dimmed labels when zoomed out.
        if (IsSearching)
            for (var i = _drawOrder.Length - 1; i >= 0; i--)
                if (_drawOrder[i].Id != _hovered && SearchMatch(_drawOrder[i].Id))
                    PlaceLabel(_drawOrder[i]);
        // Preserve the important isolated labels before crowded ordinary graph labels.
        foreach (var node in _drawOrder)
            if (node.Kind == SelectorMapNodeKind.Unique && node.Id != _hovered && !SearchMatch(node.Id))
                PlaceLabel(node);
        for (var i = _drawOrder.Length - 1; i >= 0; i--)
            if (_drawOrder[i].Kind != SelectorMapNodeKind.Unique && _drawOrder[i].Id != _hovered && !SearchMatch(_drawOrder[i].Id))
                PlaceLabel(_drawOrder[i]);
        _labelView = view;
        return true;
    }

    private void DrawPurchaseOverlay(DrawingHandleScreen h)
    {
        // No topology/layout or allocations per frame. Transform the cached edges
        // with the current pan/zoom so the overlay always stays attached to the map.
        for (var i = 0; i < _purchaseAnimation.SegmentCount; i++)
        {
            if (!_purchaseAnimation.TrySample(i, out var stroke) ||
                !_nodes.TryGetValue(stroke.From, out var from) || !_nodes.TryGetValue(stroke.To, out var to))
                continue;
            if (stroke.Confirmed && (!IsStudied(from.Id) || !IsStudied(to.Id)))
                continue;
            var a = Screen(from.Position);
            var b = Screen(to.Position);
            var start = Vector2.Lerp(a, b, stroke.Start);
            var end = Vector2.Lerp(a, b, stroke.End);
            var color = stroke.Confirmed ? PurchaseConfirmed : PurchasePending;
            Stroke(h, start, end, 6 * UIScale, color.WithAlpha(stroke.Alpha * .18f));
            Stroke(h, start, end, 3 * UIScale, color.WithAlpha(stroke.Alpha * .9f));
        }
    }

    private void DrawGrid(DrawingHandleScreen h)
    {
        // World-locked grid; keep density bounded even when zoomed far out.
        var step = 32 * Scale;
        while (step < 13 * UIScale)
            step *= 2;
        while (step > 52 * UIScale)
            step /= 2;
        DrawGridLines(step, Grid);
        DrawGridLines(step * 4, MajorGrid);

        void DrawGridLines(float spacing, Color c)
        {
            var origin = Origin;
            var x0 = origin.X - MathF.Floor(origin.X / spacing) * spacing;
            var y0 = origin.Y - MathF.Floor(origin.Y / spacing) * spacing;
            for (var x = x0; x < PixelWidth; x += spacing)
                h.DrawLine(new Vector2(x, 0), new Vector2(x, PixelHeight), c);
            for (var y = y0; y < PixelHeight; y += spacing)
                h.DrawLine(new Vector2(0, y), new Vector2(PixelWidth, y), c);
        }
    }

    private void DrawNode(DrawingHandleScreen h, SelectorMapNode n, Vector2 p, float r)
    {
        var studied = IsStudied(n.Id);
        var planned = _plan.Contains(n.Id) && !studied;
        var hovered = n.Id == _hovered;

        var accent = n.Kind switch
        {
            SelectorMapNodeKind.Root => Active,
            SelectorMapNodeKind.Keystone => Key,
            SelectorMapNodeKind.Unique => Unique,
            SelectorMapNodeKind.Transition => Mutation,
            SelectorMapNodeKind.Major => Major,
            _ => Minor
        };
        var fill = studied ? ActiveFill : planned ? PlannedFill : n.Kind switch
        {
            SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Unique => KeyFill,
            SelectorMapNodeKind.Transition => MutationFill,
            _ => DefaultFill
        };
        var rim = studied ? Active : planned ? Planned : accent;
        var sides = n.Kind switch
        {
            SelectorMapNodeKind.Root or SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Unique => 8,
            SelectorMapNodeKind.Major => 6,
            SelectorMapNodeKind.Transition => 4,
            _ => 20
        };
        if (planned || hovered || n.Id == _focusedUnique)
            Shape(h, p, r + 5 * UIScale, sides, (hovered ? Hover : Planned).WithAlpha(.12f), true);
        if (SearchMatch(n.Id))
            Shape(h, p, r + 7 * UIScale, sides, SearchAccent, false);
        if (n.Kind is SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Transition or SelectorMapNodeKind.Unique)
            Shape(h, p, r + 2.5f * UIScale, sides, NodeColor(n.Id, accent), false);

        Shape(h, p, r, sides, NodeColor(n.Id, rim), true);
        Shape(h, p, Math.Max(.25f, r - Math.Max(1f, 1.25f * UIScale)), sides, NodeColor(n.Id, fill), true);
        if (hovered || n.Id == _focusedUnique)
            Shape(h, p, r + 4.5f * UIScale, sides, Hover, false);
        DrawGlyph(h, n.Kind, n.Glyph, p, r, NodeColor(n.Id, n.Kind == SelectorMapNodeKind.Unique ? Unique : n.Kind == SelectorMapNodeKind.Keystone ? Key : rim));
    }

    private void Shape(DrawingHandleScreen h, Vector2 p, float r, int sides, Color c, bool filled)
    {
        if (sides == 20)
        {
            h.DrawCircle(p, r, c, filled);
            return;
        }
        var vertices = _shapeVertices.AsSpan(0, sides);
        var phase = sides == 4 ? -MathF.PI / 2 : -MathF.PI / 2 + MathF.PI / sides;
        for (var i = 0; i < sides; i++)
        {
            var angle = phase + 2 * MathF.PI * i / sides;
            vertices[i] = p + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * r;
        }
        h.DrawPrimitives(filled ? DrawPrimitiveTopology.TriangleFan : DrawPrimitiveTopology.LineLoop, vertices, c);
    }

    private void Stroke(DrawingHandleScreen h, Vector2 a, Vector2 b, float width, Color color)
    {
        var direction = b - a;
        if (direction.LengthSquared() < .001f)
            return;
        var normal = Vector2.Normalize(new Vector2(-direction.Y, direction.X)) * (width / 2);
        _quadVertices[0] = a + normal;
        _quadVertices[1] = b + normal;
        _quadVertices[2] = b - normal;
        _quadVertices[3] = a - normal;
        h.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, _quadVertices.AsSpan(), color);
    }

    private void DrawGlyph(DrawingHandleScreen h, SelectorMapNodeKind kind, SelectorMapGlyph glyph, Vector2 p, float r, Color c)
    {
        // Native procedural glyphs: legible at low zoom; distinct shape, not just color.
        var a = r * .55f;
        void Line(float x1, float y1, float x2, float y2) =>
            h.DrawLine(p + a * new Vector2(x1, y1), p + a * new Vector2(x2, y2), c);
        // Preserve the identifying root/transition marks even if a glyph is assigned externally.
        if (kind is not (SelectorMapNodeKind.Root or SelectorMapNodeKind.Transition)
            && (kind != SelectorMapNodeKind.Minor || r >= 8) && glyph != SelectorMapGlyph.Default)
        {
            switch (glyph)
            {
                case SelectorMapGlyph.Yield:
                    h.DrawCircle(p + new Vector2(0, .25f * a), .65f * a, c, false);
                    Line(0,-.4f,0,-1); Line(0,-.75f,.6f,-.95f);
                    return;
                case SelectorMapGlyph.Potency:
                    Line(.12f,-1,-.65f,.1f); Line(-.65f,.1f,0,.1f);
                    Line(0,.1f,-.12f,1); Line(-.12f,1,.65f,-.12f);
                    Line(.65f,-.12f,0,-.12f); Line(0,-.12f,.12f,-1);
                    return;
                case SelectorMapGlyph.Time:
                    h.DrawCircle(p,.9f*a,c,false); Line(0,0,0,-.6f); Line(0,0,.5f,.3f);
                    return;
                case SelectorMapGlyph.Cycle:
                    h.DrawCircle(p,.8f*a,c,false); Line(.55f,-.75f,.95f,-.9f); Line(.55f,-.75f,.85f,-.35f);
                    return;
                case SelectorMapGlyph.Chemistry:
                    Line(-.45f,-1,.45f,-1); Line(-.22f,-1,-.22f,-.25f); Line(.22f,-1,.22f,-.25f);
                    Line(-.22f,-.25f,-.75f,.8f); Line(.22f,-.25f,.75f,.8f); Line(-.75f,.8f,.75f,.8f);
                    Line(-.45f,.34f,.45f,.34f);
                    return;
                case SelectorMapGlyph.Water:
                    Line(0,-1,-.6f,-.1f); Line(0,-1,.6f,-.1f);
                    Line(-.6f,-.1f,-.6f,.46f); Line(.6f,-.1f,.6f,.46f);
                    Line(-.6f,.46f,0,.95f); Line(.6f,.46f,0,.95f);
                    return;
                case SelectorMapGlyph.Shield:
                    Line(0,-1,-.8f,-.55f); Line(0,-1,.8f,-.55f);
                    Line(-.8f,-.55f,-.7f,.25f); Line(.8f,-.55f,.7f,.25f);
                    Line(-.7f,.25f,0,1); Line(.7f,.25f,0,1);
                    return;
                case SelectorMapGlyph.Seed:
                    Line(-.7f,.8f,-.8f,-.25f); Line(-.8f,-.25f,.6f,-.8f);
                    Line(.6f,-.8f,.8f,.25f); Line(.8f,.25f,-.7f,.8f); Line(-.7f,.8f,.5f,-.55f);
                    return;
                case SelectorMapGlyph.Storage:
                    Line(-.8f,-.7f,.8f,-.7f); Line(-.8f,-.7f,-.8f,.8f);
                    Line(.8f,-.7f,.8f,.8f); Line(-.8f,.8f,.8f,.8f);
                    Line(-.8f,-.2f,.8f,-.2f); Line(-.22f,.3f,.22f,.3f);
                    return;
                case SelectorMapGlyph.Life:
                    Line(-.9f,0,-.4f,0); Line(-.4f,0,-.1f,-.75f);
                    Line(-.1f,-.75f,.25f,.7f); Line(.25f,.7f,.5f,0); Line(.5f,0,.9f,0);
                    return;
            }
        }
        switch (kind)
        {
            case SelectorMapNodeKind.Root:
                Line(0, 1, 0, -.2f);
                Line(0, .1f, -.75f, -.65f);
                Line(-.75f, -.65f, -.7f, .05f);
                Line(-.7f, .05f, 0, .36f);
                Line(0, .15f, .7f, -.7f);
                Line(.7f, -.7f, .8f, -.04f);
                Line(.8f, -.04f, 0, .5f);
                break;
            case SelectorMapNodeKind.Minor:
                h.DrawCircle(p, Math.Max(1.5f * UIScale, r * .19f), c);
                break;
            case SelectorMapNodeKind.Major:
                // Sample register: four short brackets and a core.
                Line(-1,-.4f,-1,-1); Line(-1,-1,-.4f,-1);
                Line(1,-.4f,1,-1); Line(1,-1,.4f,-1);
                Line(-1,.4f,-1,1); Line(-1,1,-.4f,1);
                Line(1,.4f,1,1); Line(1,1,.4f,1);
                h.DrawCircle(p, r * .13f, c);
                break;
            case SelectorMapNodeKind.Unique:
            case SelectorMapNodeKind.Keystone:
                _quadVertices[0] = p + new Vector2(-a, 0);
                _quadVertices[1] = p + new Vector2(0, -a);
                _quadVertices[2] = p + new Vector2(a, 0);
                _quadVertices[3] = p + new Vector2(0, a);
                h.DrawPrimitives(DrawPrimitiveTopology.LineLoop, _quadVertices.AsSpan(), c);
                Line(-.45f,0,.45f,0); Line(0,-.45f,0,.45f);
                break;
            case SelectorMapNodeKind.Transition:
                // Double helix, straight strokes keep it crisp on the scanner display.
                Line(-.55f,-1,.55f,-.5f); Line(.55f,-.5f,-.55f,.5f); Line(-.55f,.5f,.55f,1);
                Line(.55f,-1,-.55f,-.5f); Line(-.55f,-.5f,.55f,.5f); Line(.55f,.5f,-.55f,1);
                Line(-.4f,-.7f,.4f,-.7f); Line(-.3f,0,.3f,0); Line(-.4f,.7f,.4f,.7f);
                break;
        }
    }

    // Reserve the entire visible node, including plan, hover, key and search rings.
    private float LabelObstacleRadius(SelectorMapNode node)
    {
        var ring = SearchMatch(node.Id) ? 7f : _plan.Contains(node.Id) || node.Id == _hovered || node.Id == _focusedUnique ? 5f :
            node.Kind is SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Transition or SelectorMapNodeKind.Unique ? 2.5f : 0f;
        return Radius(node.Kind) + (ring + 1.5f) * UIScale;
    }

    private void PlaceLabel(SelectorMapNode n)
    {
        var hovered = n.Id == _hovered;
        if (string.IsNullOrEmpty(n.Label) || (n.Kind == SelectorMapNodeKind.Minor && !hovered && !SearchMatch(n.Id) && _zoom < 1.65f))
            return;
        var p = Screen(n.Position);
        if (!hovered && (p.X < 0 || p.Y < 0 || p.X > PixelWidth || p.Y > PixelHeight))
            return;
        var key = n.Kind is SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Transition or SelectorMapNodeKind.Unique;
        var font = key ? _emphasisLabel : _label;
        var fontScale = UIScale;
        var pad = 1.5f * UIScale;
        var width = LabelWidth(font, n.Label, fontScale);
        // A hover name must remain readable at a clipped viewport edge. Only shrink an
        // exceptionally long hovered label if its full width cannot fit the viewport.
        var usableWidth = Math.Max(1f, PixelWidth - 2 * pad - 2 * UIScale);
        if (hovered && width > usableWidth)
        {
            fontScale *= usableWidth / width;
            width = LabelWidth(font, n.Label, fontScale);
        }
        var size = new Vector2(width + 2 * pad, font.GetHeight(fontScale) + 2 * pad);
        var gap = LabelObstacleRadius(n) + UIScale;
        var bounds = default(UIBox2);
        var anchor = -1;
        var bestEdgeCount = int.MaxValue;
        // Stable, node-relative anchors. Bottom is preferred, then top, sides and
        // corners. Reject every collision with another label or any visible glyph.
        for (var i = 0; i < 8; i++)
        {
            var candidate = UIBox2.FromDimensions(LabelOrigin(p, size, gap, i), size);
            if (!LabelInsideViewport(candidate) || LabelIntersects(candidate))
                continue;
            var edgeCount = LabelEdgeCount(candidate, bestEdgeCount);
            if (edgeCount >= bestEdgeCount)
                continue;
            bounds = candidate;
            anchor = i;
            bestEdgeCount = edgeCount;
            if (edgeCount == 0)
                break;
        }
        if (anchor < 0)
        {
            if (!hovered)
                return; // Hidden labels remain available by hovering the node.
            // In a crowded corner there may be no collision-free position. Reserve
            // a clamped, opaque hover label rather than clipping or losing the name.
            var origin = LabelOrigin(p, size, gap, 0);
            origin.X = Math.Clamp(origin.X, 0, Math.Max(0, PixelWidth - size.X));
            origin.Y = Math.Clamp(origin.Y, 0, Math.Max(0, PixelHeight - size.Y));
            bounds = UIBox2.FromDimensions(origin, size);
        }
        _labelBounds.Add(bounds);
        _placedLabels.Add(new(n, bounds, font, fontScale, pad, p, gap, anchor));
    }

    private void PaintLabel(DrawingHandleScreen h, PlacedLabel label)
    {
        var (n, bounds, font, fontScale, pad, p, gap, anchor) = label;
        var hovered = n.Id == _hovered;
        var key = n.Kind is SelectorMapNodeKind.Keystone or SelectorMapNodeKind.Transition or SelectorMapNodeKind.Unique;
        var color = n.Kind == SelectorMapNodeKind.Unique ? Unique : n.Kind == SelectorMapNodeKind.Transition ? Mutation : key ? Key : Text;
        var ink = hovered ? Hover : SearchMatch(n.Id) ? SearchAccent : NodeColor(n.Id, color);
        if (anchor != 0 && n.Kind != SelectorMapNodeKind.Unique)
        {
            // Short, subdued tether distinguishes a displaced label from its neighbours.
            var nearest = Vector2.Clamp(p, new Vector2(bounds.Left, bounds.Top), new Vector2(bounds.Right, bounds.Bottom));
            var delta = nearest - p;
            var distance = delta.Length();
            if (distance > gap)
                h.DrawLine(p + delta / distance * (gap - UIScale), nearest, ink.WithAlpha(.45f));
        }
        // A quiet panel-coloured backing keeps the rare unavoidable edge crossing
        // behind the text, not on it. Do not mask graph links outside the label.
        h.DrawRect(bounds, Background.WithAlpha(hovered ? .98f : .94f));
        if (hovered)
            h.DrawRect(bounds, ink.WithAlpha(.55f), false);
        h.DrawString(font, new Vector2(bounds.Left + pad, bounds.Top + pad), n.Label, fontScale, ink,
            new TextOutline(1 * UIScale, Background));
    }

    private static float LabelWidth(Font font, string text, float scale)
    {
        var width = 0f;
        foreach (var rune in text.EnumerateRunes())
            if (font.TryGetCharMetrics(rune, scale, out var metrics))
                width += metrics.Advance;
        return width;
    }

    // Positions are always relative to the owning node, never graph-world coordinates.
    private static Vector2 LabelOrigin(Vector2 p, Vector2 size, float gap, int anchor) => anchor switch
    {
        0 => p + new Vector2(-size.X / 2, gap),
        1 => p + new Vector2(-size.X / 2, -gap - size.Y),
        2 => p + new Vector2(gap, -size.Y / 2),
        3 => p + new Vector2(-gap - size.X, -size.Y / 2),
        4 => p + new Vector2(gap, gap),
        5 => p + new Vector2(-gap - size.X, gap),
        6 => p + new Vector2(gap, -gap - size.Y),
        _ => p + new Vector2(-gap - size.X, -gap - size.Y)
    };

    private bool LabelInsideViewport(UIBox2 box) =>
        box.Left >= 0 && box.Top >= 0 && box.Right <= PixelWidth && box.Bottom <= PixelHeight;

    private bool LabelIntersects(UIBox2 box)
    {
        foreach (var node in _nodeLabelObstacles)
            if (node.Intersects(box))
                return true;
        foreach (var label in _labelBounds)
            if (label.Intersects(box))
                return true;
        return false;
    }

    private int LabelEdgeCount(UIBox2 box, int limit)
    {
        var count = 0;
        foreach (var (a, b) in _labelEdgeSegments)
            if (SegmentIntersectsLabel(a, b, box) && ++count >= limit)
                break;
        return count;
    }

    // Segment/rectangle clipping: prefer an anchor with no graph edge under the text.
    private static bool SegmentIntersectsLabel(Vector2 a, Vector2 b, UIBox2 box)
    {
        if (MathF.Max(a.X, b.X) < box.Left || MathF.Min(a.X, b.X) > box.Right ||
            MathF.Max(a.Y, b.Y) < box.Top || MathF.Min(a.Y, b.Y) > box.Bottom)
            return false;
        var enter = 0f;
        var leave = 1f;
        return ClipAxis(a.X, b.X - a.X, box.Left, box.Right, ref enter, ref leave) &&
               ClipAxis(a.Y, b.Y - a.Y, box.Top, box.Bottom, ref enter, ref leave);
    }

    private static bool ClipAxis(float origin, float delta, float min, float max, ref float enter, ref float leave)
    {
        if (MathF.Abs(delta) < .0001f)
            return origin >= min && origin <= max;
        var near = (min - origin) / delta;
        var far = (max - origin) / delta;
        if (near > far)
            (near, far) = (far, near);
        enter = MathF.Max(enter, near);
        leave = MathF.Min(leave, far);
        return enter <= leave;
    }
}
