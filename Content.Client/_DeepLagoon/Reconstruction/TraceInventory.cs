using System.Linq;
using System.Numerics;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Inventory;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Serialization.TypeSerializers.Implementations;

namespace Content.Client._DeepLagoon.Reconstruction;

// Use packaged art directly. GetPrototypeIcon can spawn a dummy with gameplay components.
internal sealed class TraceIcon
{
    private readonly List<(Texture Texture, Color Tint)> _layers = new();

    internal TraceIcon(string? id)
    {
        var prototypes = IoCManager.Resolve<IPrototypeManager>();
        if (string.IsNullOrEmpty(id) || !prototypes.TryIndex<EntityPrototype>(id, out var proto))
            return;
        var factory = IoCManager.Resolve<IComponentFactory>();
        if (proto.TryComp<IconComponent>(out var icon, factory))
            _layers.Add((IoCManager.Resolve<IEntityManager>().System<SpriteSystem>().GetIcon(icon), Color.White));
        else if (proto.TryComp<SpriteComponent>(out var sprite, factory))
        {
            foreach (var layer in sprite.AllLayers)
            {
                if (!layer.Visible) continue;
                var texture = layer.Texture;
                if (texture == null && layer.ActualRsi is { } rsi && layer.RsiState.IsValid &&
                    rsi.TryGetState(layer.RsiState, out var state))
                    texture = state.Frame0;
                if (texture != null) _layers.Add((texture, layer.Color * sprite.Color));
            }
            // With sprite preloading disabled prototype components have no runtime
            // layers. Read their composed resource data without spawning the item.
            if (_layers.Count == 0 && prototypes.GetPrototypeData(proto).TryGetValue("Sprite", out var data))
                LoadStaticIcon(data, sprite.Color);
        }
    }

    private void LoadStaticIcon(MappingDataNode data, Color tint)
    {
        var cache = IoCManager.Resolve<IResourceCache>();
        var path = Value(data, "sprite");
        if (data.TryGet<SequenceDataNode>("layers", out var layers))
        {
            foreach (var node in layers)
            {
                if (node is not MappingDataNode layer || bool.TryParse(Value(layer, "visible"), out var visible) && !visible)
                    continue;
                if (Value(layer, "state") is { } state)
                    Add(Value(layer, "sprite") ?? path, state);
            }
        }
        if (_layers.Count == 0) Add(path, Value(data, "state") ?? "icon");

        void Add(string? source, string state)
        {
            if (!string.IsNullOrWhiteSpace(source) &&
                cache.TryGetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / source, out var resource) &&
                resource.RSI.TryGetState(state, out var frame))
                _layers.Add((frame.Frame0, tint));
        }

        static string? Value(MappingDataNode node, string key) =>
            node.TryGet<ValueDataNode>(key, out var field) ? field.Value : null;
    }

    internal void Draw(DrawingHandleScreen h, Vector2 center, float size, float opacity = 1)
    {
        if (_layers.Count == 0)
        {
            // A missing archive prototype must still read as occupied.
            h.DrawCircle(center, size * .29f, Color.FromHex("#FFC767").WithAlpha(opacity));
            h.DrawCircle(center, size * .16f, Color.Black.WithAlpha(opacity), false);
            return;
        }
        foreach (var (texture, tint) in _layers)
        {
            var extent = new Vector2(texture.Width, texture.Height) * (size / Math.Max(texture.Width, texture.Height));
            h.DrawTextureRect(texture, UIBox2.FromDimensions(center - extent / 2, extent), tint.WithAlpha(tint.A * opacity));
        }
    }
}

internal sealed class TraceInventory : BoxContainer
{
    private const int CellSize = 48;
    private const int Gap = 2;
    private const int Columns = 5;
    // Four equipment columns, five hotbar slots and room for both scrollbars.
    internal const int PanelWidth = (4 + Columns) * (CellSize + Gap) + 30;
    private static readonly ProtoId<InventoryTemplatePrototype> DefaultTemplate = "human";
    private readonly BoxContainer _details = Column();
    private readonly List<SlotButton> _buttons = new();
    private readonly HashSet<int> _placed = new();
    private readonly Dictionary<int, TraceSlot> _items = new();
    private TraceFrame? _frame;
    private int _open;
    public event Action<int>? Follow;

    public TraceInventory()
    {
        Orientation = LayoutOrientation.Horizontal;
        SeparationOverride = 8;
        HorizontalExpand = true;
    }

    private static BoxContainer Column() => new() { Orientation = LayoutOrientation.Vertical, SeparationOverride = Gap };
    private static BoxContainer Row() => new() { Orientation = LayoutOrientation.Horizontal, SeparationOverride = Gap };

    private static InventoryTemplatePrototype Template(TraceFrame frame)
    {
        var prototypes = IoCManager.Resolve<IPrototypeManager>();
        if (frame.Prototypes.TryGetValue(frame.Selected, out var id) &&
            prototypes.TryIndex<EntityPrototype>(id, out var proto) &&
            proto.TryComp<InventoryComponent>(out var inventory, IoCManager.Resolve<IComponentFactory>()) &&
            prototypes.TryIndex(inventory.TemplateId, out InventoryTemplatePrototype? template))
            return template;
        return prototypes.Index(DefaultTemplate);
    }

    internal void UpdateFrame(TraceFrame frame)
    {
        if (!Visible)
        {
            _frame = null;
            _open = 0;
            return;
        }

        if (_frame == null || _frame.Round != frame.Round || _frame.Selected != frame.Selected)
            _open = 0;
        else if (_frame.CanDrive == frame.CanDrive && _frame.Slots.SequenceEqual(frame.Slots) &&
                 _frame.Prototypes.GetValueOrDefault(frame.Selected) == frame.Prototypes.GetValueOrDefault(frame.Selected) &&
                 frame.Slots.All(s => _frame.Prototypes.GetValueOrDefault(s.Id) == frame.Prototypes.GetValueOrDefault(s.Id)))
            return;

        _frame = frame;
        _items.Clear();
        foreach (var item in frame.Slots) _items[item.Id] = item;
        if (!_items.ContainsKey(_open)) _open = 0;
        _placed.Clear();
        _buttons.Clear();
        _details.Orphan();
        RemoveAllChildren();
        var clothes = Column();
        var side = Column();
        side.HorizontalExpand = true;
        AddChild(clothes);
        AddChild(side);

        var slots = Template(frame).Slots.Where(s => s.ShowInWindow).ToArray();
        var grid = slots.Where(s => s.SlotGroup == "Default" &&
            s.UIWindowPosition.X is >= 0 and < 6 && s.UIWindowPosition.Y is >= 0 and < 12).ToArray();
        if (grid.Length != 0)
        {
            var width = grid.Max(s => s.UIWindowPosition.X) + 1;
            for (var y = grid.Max(s => s.UIWindowPosition.Y); y >= 0; y--)
            {
                var row = Row();
                clothes.AddChild(row);
                for (var x = 0; x < width; x++)
                {
                    var slot = grid.FirstOrDefault(s => s.UIWindowPosition == new Vector2i(x, y));
                    if (slot != null) AddSlot(row, slot);
                    else row.AddChild(new Control { SetSize = new Vector2(CellSize) });
                }
            }
        }

        var hotbar = Row();
        side.AddChild(hotbar);
        foreach (var slot in slots.Where(s => s.SlotGroup == "SecondHotbar"))
            AddSlot(hotbar, slot);
        AddSlot(hotbar, "left hand", "Левая рука", "hand_l", "SlotBackground");
        AddSlot(hotbar, "right hand", "Правая рука", "hand_r", "SlotBackground");
        var pockets = Row();
        side.AddChild(pockets);
        foreach (var slot in slots.Where(s => s.SlotGroup is not ("SecondHotbar" or "Default")))
            AddSlot(pockets, slot);
        _details.HorizontalExpand = true;
        side.AddChild(_details);
        Open(_open);
    }

    private void AddSlot(BoxContainer row, SlotDefinition slot) =>
        AddSlot(row, slot.Name, slot.DisplayName, slot.TextureName, slot.FullTextureName);

    private void AddSlot(BoxContainer row, string name, string title, string texture, string full)
    {
        var frame = _frame!;
        var item = frame.Slots.FirstOrDefault(s => s.Parent == frame.Selected &&
            (s.Slot == name || s.Slot == "body_part_slot_" + name));
        var button = new SlotButton(item?.Id ?? 0, "Slots/" + texture, full,
            item == null ? null : new TraceIcon(frame.Prototypes.GetValueOrDefault(item.Id)))
        {
            Name = "ReviewSlot_" + name,
            ToolTip = item == null ? title + " · пусто" : title + "\n" + item.Label,
        };
        if (item != null)
        {
            _placed.Add(item.Id);
            button.HasContents = frame.Slots.Any(s => s.Parent == item.Id);
        }
        button.OnPressed += _ => Open(item?.Id ?? 0);
        _buttons.Add(button);
        row.AddChild(button);
    }

    private void Open(int id)
    {
        _open = id;
        var frame = _frame!;
        _details.RemoveAllChildren();
        foreach (var button in _buttons)
            button.Active = id != 0 && button.Item == id;
        if (!_items.TryGetValue(id, out var selected))
        {
            _details.AddChild(new Label { Text = "ЛКМ · осмотреть слот" });
            // Keep unusual containers and extra hands accessible even on older templates.
            ListItems(frame.Slots.Where(s => s.Parent == frame.Selected && !_placed.Contains(s.Id)));
            return;
        }

        _details.AddChild(new Label { Text = selected.Label, ToolTip = selected.Label, ClipText = true });
        var nav = Row();
        var back = new Button { Text = "←", ToolTip = "На уровень выше" };
        back.OnPressed += _ => Open(selected.Parent == frame.Selected ? 0 : selected.Parent);
        var follow = new Button { Text = "Следить", ToolTip = "Следить за предметом", Disabled = !frame.CanDrive };
        follow.OnPressed += _ => Follow?.Invoke(id);
        nav.AddChild(back);
        nav.AddChild(follow);
        _details.AddChild(nav);
        var children = frame.Slots.Where(s => s.Parent == id).ToArray();
        if (children.Length == 0) _details.AddChild(new Label { Text = "Нет вложений" });
        else ListItems(children);
    }

    private void ListItems(IEnumerable<TraceSlot> items)
    {
        var list = new GridContainer { Columns = Columns, HSeparationOverride = Gap, VSeparationOverride = Gap };
        foreach (var item in items)
        {
            var icon = new SlotButton(item.Id, "SlotBackground", "SlotBackground",
                new TraceIcon(_frame!.Prototypes.GetValueOrDefault(item.Id)))
            {
                Name = "ReviewItem_" + item.Id,
                ToolTip = item.Label,
                HasContents = _frame.Slots.Any(s => s.Parent == item.Id),
            };
            icon.OnPressed += _ => Open(item.Id);
            list.AddChild(icon);
        }
        if (list.ChildCount == 0) return;
        var scroll = new ScrollContainer
        {
            HorizontalExpand = true, HScrollEnabled = false, ReturnMeasure = true,
            MaxHeight = 3 * (CellSize + Gap) - Gap,
        };
        scroll.AddChild(list);
        _details.AddChild(scroll);
    }

    private sealed class SlotButton : BaseButton
    {
        private readonly TraceIcon? _icon;
        private readonly string _empty, _occupied;
        private Texture? _background;
        internal readonly int Item;
        internal bool Active, HasContents;

        internal SlotButton(int item, string empty, string occupied, TraceIcon? icon)
        {
            Item = item;
            _empty = empty;
            _occupied = occupied;
            _icon = icon;
            SetSize = new Vector2(CellSize);
            UpdateBackground();
        }

        private void UpdateBackground() =>
            _background = Theme.ResolveTextureOrNull(_icon != null ? _occupied : _empty)?.Texture ??
                Theme.ResolveTextureOrNull("SlotBackground")?.Texture;

        protected override void OnThemeUpdated()
        {
            base.OnThemeUpdated();
            UpdateBackground();
        }

        protected override void Draw(DrawingHandleScreen h)
        {
            if (_background != null) h.DrawTextureRect(_background, PixelSizeBox);
            else h.DrawRect(PixelSizeBox, Color.FromHex("#293845"));
            _icon?.Draw(h, (Vector2)PixelSize / 2, PixelHeight * .9f);
            if (HasContents)
                h.DrawCircle((Vector2)PixelSize - new Vector2(5 * UIScale), 2.5f * UIScale, Color.Cyan);
            if (Active || DrawMode is DrawModeEnum.Hover or DrawModeEnum.Pressed)
                h.DrawRect(PixelSizeBox, Active ? Color.Cyan : Color.White, false);
        }
    }
}
