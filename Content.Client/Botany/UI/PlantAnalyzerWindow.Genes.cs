using System.Numerics;
using Content.Shared.Botany;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Client.Botany.UI;

public sealed partial class PlantAnalyzerWindow
{
    public event Action<PlantGeneMessage>? OnGeneAction;
    private readonly AnalyzerGeneDrawer _drawer = new();
    private readonly Dictionary<PlantGene, AnalyzerGeneRow> _traitRows = [];
    private BotanyAnalyzerState? _geneState;
    private PlantGene? _selectedTrait;

    private bool _drawerChooseDock = true;
    private bool _drawerDockRight;
    private float _drawerCollapsedOffset;
    private Vector2 _drawerViewport;

    private void InitializeGenes()
    {
        Bind(PlantGene.Endurance, EnduranceRow);
        Bind(PlantGene.Yield, YieldRow);
        Bind(PlantGene.Lifespan, LifespanRow);
        Bind(PlantGene.Maturation, MaturationRow);
        Bind(PlantGene.Production, ProductionRow);
        Bind(PlantGene.Potency, PotencyRow);
        _drawer.ActionRequested += message => OnGeneAction?.Invoke(message);
        _drawer.Toggled += () =>
        {
            PositionDrawer(refreshSpace: true);
            RefreshRows();
        };
        OnOpen += () =>
        {
            if (Parent == null || _drawer.Parent != null)
                return;
            // A sibling, not a measured child: opening it cannot resize or move the instrument.
            Parent.AddChild(_drawer);
            Parent.OnChildMoved += KeepDrawerAboveWindow;
            PlaceDrawerAboveWindow();
            // BaseWindow.Open(position) places the host after invoking OnOpen.
            // Choose and reveal the dock on the first frame with the final position.
            _drawerChooseDock = true;
        };
        OnVisibilityChanged += _ => _drawer.Visible = VisibleInTree;

        void Bind(PlantGene gene, AnalyzerGeneRow row)
        {
            _traitRows.Add(gene, row);
            row.OnKeyBindDown += args =>
            {
                if (args.Function != EngineKeyFunctions.UIClick || !_drawer.Expanded ||
                    _geneState is not { } state || !state.Genes.ContainsKey(gene))
                    return;
                args.Handle();
                _selectedTrait = gene;
                _drawer.UpdateState(state, gene);
                RefreshRows();
            };
        }
    }

    protected override void ExitedTree()
    {
        if (_drawer.Parent != null)
            _drawer.Parent.OnChildMoved -= KeepDrawerAboveWindow;
        _drawer.Orphan();
        base.ExitedTree();
    }

    private void RefreshRows()
    {
        foreach (var (gene, row) in _traitRows)
        {
            row.Highlighted = _drawer.Expanded && _selectedTrait == gene;
            row.SetInteractive(_drawer.Expanded && _geneState?.Genes.ContainsKey(gene) == true);
        }
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        PositionDrawer();
    }

    private void KeepDrawerAboveWindow(ControlChildMovedEventArgs args)
    {
        if (args.Control == this)
            PlaceDrawerAboveWindow();
    }

    private void PlaceDrawerAboveWindow()
    {
        // Keep the drawer adjacent to THIS window, not above an unrelated modal.
        var windowIndex = GetPositionInParent();
        var drawerIndex = _drawer.GetPositionInParent();
        _drawer.SetPositionInParent(drawerIndex < windowIndex ? windowIndex : windowIndex + 1);
    }

    private static (Vector2 Position, Vector2 Size) Geometry(BotanyWindow window) =>
        (window.Position, new Vector2(window.Width > 0 ? window.Width : window.SetWidth,
            window.Height > 0 ? window.Height : window.SetHeight));

    private void PositionDrawer(bool refreshSpace = false)
    {
        if (_drawer.Parent is not { } parent || parent.Width <= 0 || parent.Height <= 0)
            return;

        var host = Geometry(this);
        _drawer.FitWidth(parent.Width);
        var size = new Vector2(_drawer.DrawerWidth, host.Size.Y);
        if (_drawer.SetSize != size)
            _drawer.SetSize = size;

        var reflow = _drawerChooseDock || refreshSpace || _drawerViewport != parent.Size;
        if (reflow)
        {
            // The selector is independent. Choose the analyzer edge needing
            // the least movement to reveal its own bank, on an explicit toggle
            // or structural layout change, never on an ordinary drag.
            if (_drawer.Expanded || !refreshSpace)
            {
                var wantedWidth = _drawer.Expanded ? size.X : _drawer.ExpandedWidthFor(parent.Width);
                var left = MathF.Abs(DrawerRevealDelta(false, wantedWidth));
                var right = MathF.Abs(DrawerRevealDelta(true, wantedWidth));
                if (left != right)
                    _drawerDockRight = right < left;
            }

            _drawerCollapsedOffset = 0f;
            if (_drawer.Expanded)
            {
                // A full menu is always OUTSIDE the analyzer. If the screen is
                // too narrow, move only the analyzer once, not the drawer over
                // the readings. Do not clamp later drags to the screen.
                ShiftAnalyzer(DrawerRevealDelta(_drawerDockRight, size.X));
            }
            else
            {
                // A 24px collapsed tab may sit on the analyzer's edge when
                // there is physically no outside room. The full bank never
                // overlaps the analyzer.
                var x = DrawerX(_drawerDockRight, size.X);
                var maxX = MathF.Max(0f, parent.Width - size.X);
                var tabX = _drawerDockRight
                    ? Math.Clamp(MathF.Min(x, maxX), host.Position.X, x)
                    : Math.Clamp(MathF.Max(x, 0f), x, host.Position.X + host.Size.X - size.X);
                if (refreshSpace && (tabX < 0f || tabX > maxX))
                {
                    // The expanded tab could still be visible after its host
                    // was dragged off-screen. Closing must leave a reachable tab.
                    ShiftAnalyzer(DrawerRevealDelta(_drawerDockRight, size.X));
                }
                else
                    _drawerCollapsedOffset = tabX - x;
            }
            _drawerViewport = parent.Size;
            _drawerChooseDock = false;
        }

        // A viewport/scale change may reduce the fitted analyzer width.
        // Never allow a cached collapsed inset to exceed the current host.
        _drawerCollapsedOffset = _drawerDockRight
            ? Math.Clamp(_drawerCollapsedOffset, -host.Size.X, 0f)
            : Math.Clamp(_drawerCollapsedOffset, 0f, host.Size.X);
        _drawer.SetDockedRight(_drawerDockRight);
        var pos = new Vector2(DrawerX(_drawerDockRight, size.X) +
            (_drawer.Expanded ? 0f : _drawerCollapsedOffset), host.Position.Y);
        if (_drawer.Position != pos)
            LayoutContainer.SetPosition(_drawer, pos);

        float DrawerX(bool right, float width) =>
            right ? host.Position.X + host.Size.X : host.Position.X - width;

        float DrawerRevealDelta(bool right, float width)
        {
            var maxX = MathF.Max(0f, parent.Width - width);
            // Keep a sliver of the analyzer reachable if the user reveals the
            // bank after moving the instrument beyond either viewport edge.
            var reach = MathF.Min(100f, MathF.Min(host.Size.X, maxX));
            var x = DrawerX(right, width);
            return Math.Clamp(x, right ? reach : 0f, right ? maxX : maxX - reach) - x;
        }

        void ShiftAnalyzer(float delta)
        {
            if (delta == 0f)
                return;
            LayoutContainer.SetPosition(this, host.Position + new Vector2(delta, 0f));
            host = Geometry(this);
        }
    }

    private void UpdateGenes(BotanyAnalyzerState state)
    {
        _geneState = state;
        if (_selectedTrait is { } gene && !state.Genes.ContainsKey(gene))
            _selectedTrait = null;
        _drawer.UpdateState(state, _selectedTrait);
        RefreshRows();
    }
}

public sealed class AnalyzerGeneRow : BoxContainer
{
    internal bool Highlighted;
    private bool _interactive;
    private bool _hovered;
    private static readonly Color Selection = Color.FromHex("#25474D");
    private static readonly Color Hover = Color.FromHex("#213C43");

    public AnalyzerGeneRow()
    {
        OnMouseEntered += _ => _hovered = _interactive;
        OnMouseExited += _ => _hovered = false;
    }

    internal void SetInteractive(bool interactive)
    {
        _interactive = interactive;
        MouseFilter = interactive ? MouseFilterMode.Stop : MouseFilterMode.Ignore;
        if (!interactive)
            _hovered = false;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        if (Highlighted || _interactive && _hovered)
            handle.DrawRect(UIBox2.FromDimensions(Vector2.Zero, PixelSize), Highlighted ? Selection : Hover);
        base.Draw(handle);
    }
}
