using System.Linq;
using System.Numerics;
using Content.Shared.StatusIcon;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.UserInterface.Systems.Ghost.Controls;

public sealed partial class GhostTargetWindow
{
    private readonly Dictionary<string, Button> _tabs = new();
    private readonly List<(string Id, string Text)> _options = new();

    private void InitializeNative()
    {
        SearchBar.OnTextChanged += args => Change("search", args.Text);
        Companies.OnItemSelected += args =>
        {
            if (args.Id >= 0 && args.Id < _options.Count)
                Change("company", _options[args.Id].Id);
        };
        Fold.OnPressed += _ => Change("fold");
        GhostnadoButton.OnPressed += _ => Change("most");
        MapButton.OnPressed += _ => Change("map");
        foreach (var filter in GhostTargetList.Filters)
        {
            var button = new Button
            {
                HorizontalExpand = true, ClipText = true, MinHeight = 32,
                SizeFlagsStretchRatio = filter switch { "all" => 0.75f, "off" => 1.4f, _ => 1f },
            };
            button.OnPressed += _ => Change("filter", filter);
            Tabs.AddChild(button);
            _tabs.Add(filter, button);
        }
    }

    private static Color Accent(string key) => Color.FromHex(key switch
    {
        "live" or "Colonial" => "#78DFAD",
        "dead" or "TheViperGroup" or "USSP" => "#FF9096",
        "crit" => "#FFAD64",
        "off" or "PDV" => "#EFC477",
        "ghost" => "#C5A9FF",
        "None" => "#BDC8D7",
        _ => "#9ED9FF",
    });

    private void RenderNative()
    {
        SearchBar.SetText(_list.Search, invokeEvent: false);
        if (_options.Count == 0 || !_options.Skip(1).SequenceEqual(_list.Companies))
        {
            Companies.Clear();
            _options.Clear();
            _options.Add(("", TextFor("companies")));
            _options.AddRange(_list.Companies);
            for (var i = 0; i < _options.Count; i++)
                Companies.AddItem(_options[i].Text, i);
        }
        Companies.SelectId(_options.FindIndex(option => option.Id == _list.Company));
        Toolbar.Visible = Tabs.Visible = !_list.Points;
        Fold.Text = TextFor(_list.ExpandAll ? "expand" : "collapse");
        Fold.Disabled = !_list.CanFold;
        MapButton.Text = _list.Points ? TextFor("back") : $"{TextFor("map")}  {_list.PointCount}";
        MapButton.Disabled = !_list.Points && _list.PointCount == 0;
        GhostnadoButton.ToolTip = GhostnadoButton.Text;
        foreach (var (key, button) in _tabs)
        {
            button.Text = $"{TextFor("filter-" + key)}  {_list.Counts[key]}";
            button.ToolTip = button.Text;
            button.Label.FontColorOverride = Accent(key);
            button.StyleBoxOverride = key == _list.Filter
                ? new StyleBoxFlat { BackgroundColor = Color.FromHex("#294455"), BorderColor = Accent(key), BorderThickness = new Thickness(1) }
                : null;
        }

        ButtonContainer.RemoveAllChildren();
        if (_list.Rows.Count == 0)
        {
            ButtonContainer.AddChild(new Label
            {
                Text = TextFor(_warps == null ? "loading" : "empty"),
                HorizontalAlignment = HAlignment.Center,
            });
            if (_warps != null && !_list.Points)
            {
                var reset = new Button { Text = TextFor("reset"), HorizontalAlignment = HAlignment.Center };
                reset.OnPressed += _ => Change("reset");
                ButtonContainer.AddChild(reset);
            }
            return;
        }

        var sprites = IoCManager.Resolve<IEntityManager>().System<SpriteSystem>();
        foreach (var row in _list.Rows)
            ButtonContainer.AddChild(NativeRow(row, sprites));
    }

    private ContainerButton NativeRow(GhostTargetList.Row row, SpriteSystem sprites)
    {
        var group = row.Kind == "group";
        var role = row.Kind == "role";
        var background = Color.FromHex(group ? "#253545" : role ? "#202A34" : "#1A2028");
        var style = new StyleBoxFlat
        {
            BackgroundColor = background,
            BorderColor = Accent(row.Id),
            BorderThickness = new Thickness(group ? 3 : 0, 0, 0, 0),
        };
        var button = new ContainerButton { StyleBoxOverride = style, MinHeight = role ? 30 : 35, HorizontalExpand = true };
        button.OnMouseEntered += _ => style.BackgroundColor = Color.FromHex("#32495C");
        button.OnMouseExited += _ => style.BackgroundColor = background;
        button.OnPressed += _ => Change(row.Person == null ? "toggle" : "warp", row.Id);
        var line = new BoxContainer
        {
            HorizontalExpand = true, SeparationOverride = 9, VerticalAlignment = VAlignment.Center,
            Margin = new Thickness(group ? 10 : row.Nested ? 58 : 32, 0, 12, 0),
        };
        button.AddChild(line);
        if (row.Person is not { } target)
        {
            var color = group ? Accent(row.Id) : Color.FromHex("#CEDBE8");
            line.AddChild(new Label { Text = row.Expanded ? "▼" : "▶", FontColorOverride = color });
            line.AddChild(new Label { Text = $"{row.Text}    {row.Count}", FontColorOverride = color });
            return button;
        }

        if (!target.Warp.IsWarpPoint && _prototypes.TryIndex<JobIconPrototype>(target.Icon, out var icon))
        {
            line.AddChild(new TextureRect
            {
                TextureScale = new Vector2(2, 2), VerticalAlignment = VAlignment.Center,
                Texture = sprites.Frame0(icon.Icon),
            });
        }
        line.AddChild(new Label { Text = row.Text, ClipText = true, HorizontalExpand = true, SizeFlagsStretchRatio = 1.25f });
        button.ToolTip = TextFor("go") + " — " + row.Text;
        if (!target.Warp.IsWarpPoint)
        {
            button.ToolTip += " · " + target.Job;
            if (!row.Nested)
                line.AddChild(new Label { Text = target.Job, FontColorOverride = Color.FromHex("#B2C0D0"), HorizontalExpand = true, ClipText = true });
            line.AddChild(new Label
            {
                Text = target.Warp.Disconnected ? "× " + TextFor("off") : "",
                FontColorOverride = Accent("off"), MinWidth = 110,
            });
            line.AddChild(new Label
            {
                Text = "● " + TextFor(target.State), FontColorOverride = Accent(target.State), MinWidth = 84,
            });
        }
        line.AddChild(new Label { Text = "⊕", FontColorOverride = Accent("all") });
        return button;
    }
}
