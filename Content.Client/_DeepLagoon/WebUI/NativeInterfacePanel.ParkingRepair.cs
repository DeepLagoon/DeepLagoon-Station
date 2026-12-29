using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Controls;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._DeepLagoon.WebUI;

public sealed partial class NativeInterfacePanel
{
    private string _parkingRepairShip = "";
    // Only explicit choices survive a change. Required floors are derived from them.
    private readonly HashSet<string> _parkingRepairSelected = new();
    private NativeParkingRepairPreview.View _parkingRepairMapView = new();
    private FancyWindow? _parkingRepairConfirmation;
    private string? _parkingRepairQuoteVersion;
    private string _parkingRepairPreviousToken = "";
    private string _parkingRepairSearch = "";
    private Vector2i? _parkingRepairCell;

    private void ResetParkingRepair()
    {
        _parkingRepairShip = "";
        _parkingRepairSelected.Clear();
        _parkingRepairMapView = new();
        _parkingRepairQuoteVersion = null;
        _parkingRepairCell = null;
        _parkingRepairSearch = "";
        CloseParkingRepairConfirmation();
    }

    private void ParkingRepair(NativeUiData data, bool usable)
    {
        var working = data.Bool("working");
        var token = data.String("token");
        var version = data.String("selectionVersion");
        var quoted = data.String("selected").Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (data.String("ship") != _parkingRepairShip)
        {
            ResetParkingRepair();
            _parkingRepairShip = data.String("ship");
            _parkingRepairSelected.UnionWith(quoted);
        }
        if (_parkingRepairShip.Length == 0)
        {
            Text(_body, !_data.Bool("id") ? "Вставьте ID-карту для ремонта." : _data.Bool("recoveredParking")
                ? "Верните шаттл с парковки после восстановления." : "На ID-карте нет вашего шаттла.");
            return;
        }
        if (working)
        {
            _parkingRepairSelected.Clear();
            _parkingRepairQuoteVersion = null;
        }
        var parts = data.Array("parts").Select(ParkingDamage.Read).ToArray();
        var cells = parts.GroupBy(p => p.Cell).ToDictionary(g => g.Key, g => g.ToArray());
        if (_parkingRepairCell is { } focus && !cells.ContainsKey(focus)) _parkingRepairCell = null;
        _parkingRepairSelected.IntersectWith(parts.Select(p => p.Id));
        var enabled = usable && data.Bool("parked") && !working;
        var chosen = new HashSet<string>();
        var automatic = new HashSet<string>();
        var heading = Row();
        _body.AddChild(heading);
        heading.AddChild(new Label { Text = _data.String("shipName"), ClipText = true, HorizontalExpand = true });
        var summary = new Label { FontColorOverride = NativeParkingRepairPreview.Selected };
        heading.AddChild(summary);
        if (!data.Bool("parked") && parts.Length > 0)
        {
            Text(_body, "Для ремонта нужна бесплатная парковка.");
            Button(_body, "Поставить на парковку", () => Send("park"), usable).HorizontalAlignment = Control.HAlignment.Center;
        }
        if (working && long.TryParse(data.String("finishAtMs"), out var finish))
            _body.AddChild(new RepairCountdown(finish));
        else if (parts.Length == 0)
            Text(_body, "Нет доступных для восстановления элементов.");

        var layout = new ParkingRepairLayout { HorizontalExpand = true, SeparationOverride = 8 };
        _body.AddChild(layout);
        var left = Column();
        layout.AddChild(left);
        var map = new NativeParkingRepairPreview(data, cells, chosen, _parkingRepairMapView);
        left.AddChild(map);
        var info = new Label { ClipText = true, HorizontalExpand = true };
        left.AddChild(info);
        var legend = new WrapContainer { SeparationOverride = 8 };
        left.AddChild(legend);
        legend.AddChild(new Label { Text = "× Утрачено", FontColorOverride = NativeParkingRepairPreview.Missing });
        legend.AddChild(new Label { Text = "− Частично", FontColorOverride = NativeParkingRepairPreview.Partial });
        legend.AddChild(new Label { Text = "✓ Выбрано", FontColorOverride = NativeParkingRepairPreview.Selected });
        Button(left, "Весь шаттл", map.ResetView);
        var sidebar = Column();
        sidebar.Visible = parts.Length != 0;
        layout.AddChild(sidebar);
        var search = new LineEdit { Text = _parkingRepairSearch, PlaceHolder = "Название или координаты" };
        sidebar.AddChild(search);
        var cellBar = Row();
        sidebar.AddChild(cellBar);
        var back = new Button { Text = "‹ Список" };
        cellBar.AddChild(back);
        var cellLabel = new Label { HorizontalExpand = true };
        cellBar.AddChild(cellLabel);
        var selectCell = new Button { Text = "Выбрать все", Disabled = !enabled };
        sidebar.AddChild(selectCell);
        var scroll = new ScrollContainer { MinHeight = 248, MaxHeight = 248, HScrollEnabled = false, HorizontalExpand = true };
        var list = Column();
        scroll.AddChild(list);
        sidebar.AddChild(scroll);
        var footer = Row();
        footer.Visible = !working;
        sidebar.AddChild(footer);
        var added = new Label
        {
            HorizontalExpand = true, FontColorOverride = NativeParkingRepairPreview.Partial,
            ToolTip = "Палуба, добавленная автоматически для выбранных объектов",
        };
        footer.AddChild(added);
        var clear = new Button { Text = "Сбросить" };
        footer.AddChild(clear);
        var actions = Row();
        actions.Visible = !working;
        sidebar.AddChild(actions);
        var calculate = new Button { Text = "Рассчитать", HorizontalExpand = true };
        var all = new Button { Text = "Починить всё", HorizontalExpand = true };
        actions.AddChild(calculate);
        actions.AddChild(all);
        var rows = new List<(ParkingDamage Part, CheckBox Box)>();
        var headers = new List<(string Title, ParkingDamage[] Parts, CheckBox Box)>();
        var limits = new Dictionary<string, int>();
        var expanded = new Dictionary<string, bool>();
        back.OnPressed += _ => Focus(null);
        selectCell.OnPressed += _ =>
        {
            if (_parkingRepairCell is { } cell) Toggle(cells[cell], true);
        };
        clear.OnPressed += _ => Toggle(parts, false);
        calculate.OnPressed += _ => UserInterfaceManager.DeferAction(() => RequestQuote(false));
        all.OnPressed += _ => UserInterfaceManager.DeferAction(() => RequestQuote(true));
        search.OnTextChanged += _ => { _parkingRepairSearch = search.Text; expanded.Clear(); FillList(); };
        map.Hover += hover =>
        {
            Highlight(hover);
            if (hover is not { } cell) return;
            foreach (var (part, box) in rows)
            {
                if (part.Cell != cell) continue;
                var y = box.Position.Y;
                if (y < scroll.VScrollTarget || y + box.Height > scroll.VScrollTarget + scroll.Height)
                    scroll.VScrollTarget = Math.Max(0, y - scroll.Height / 2);
                break;
            }
        };
        map.Pick += cell =>
        {
            var entries = cells[cell];
            Focus(entries.Length > 1 ? cell : null);
            if (entries.Length == 1) Toggle(entries, !chosen.Contains(entries[0].Id));
            Highlight(cell);
        };
        FillList();
        if (!enabled || token.Length == 0 || !quoted.SetEquals(chosen) || token != _parkingRepairPreviousToken)
            CloseParkingRepairConfirmation();
        if (_parkingRepairQuoteVersion != null && _parkingRepairQuoteVersion != version)
        {
            _parkingRepairQuoteVersion = null;
            if (enabled && token.Length > 0 && token != _parkingRepairPreviousToken && quoted.SetEquals(chosen))
            {
                _parkingRepairPreviousToken = token;
                ShowParkingRepairConfirmation(data, chosen, parts.Where(p => automatic.Contains(p.Id)).ToArray());
            }
            RefreshSelection();
        }

        void Focus(Vector2i? cell)
        {
            if (cell == _parkingRepairCell) return;
            _parkingRepairCell = cell;
            expanded.Clear();
            FillList();
        }

        void Highlight(Vector2i? hover)
        {
            map.Highlight = hover ?? _parkingRepairCell;
            var caption = map.Highlight is { } cell
                ? $"{cell.X}, {cell.Y} · " + string.Join(" · ", cells[cell].Select(p => p.Name))
                : "ЛКМ выбор · ПКМ сдвиг · Колесо ±";
            info.Text = info.ToolTip = caption;
            map.ToolTip = hover == null ? null : caption;
            foreach (var (part, box) in rows)
                box.Label.FontColorOverride = part.Cell == hover ? NativeParkingRepairPreview.Partial
                    : chosen.Contains(part.Id) ? NativeParkingRepairPreview.Selected : Color.White;
            foreach (var (_, group, box) in headers)
                box.Label.FontColorOverride = hover is { } hot && cells[hot].Any(p => p.Kind == group[0].Kind)
                    ? NativeParkingRepairPreview.Partial : Color.FromHex("#B2CFE7");
        }

        void FillList()
        {
            list.RemoveAllChildren();
            rows.Clear();
            headers.Clear();
            var needle = _parkingRepairSearch.Trim();
            var position = needle.Replace(" ", "");
            search.Visible = _parkingRepairCell == null;
            cellBar.Visible = selectCell.Visible = !search.Visible;
            var found = parts;
            if (_parkingRepairCell is { } cell)
            {
                cellLabel.Text = $"Клетка {cell.X}, {cell.Y}";
                found = cells[cell];
            }
            else if (needle.Length > 0)
                found = parts.Where(p => p.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    p.Coordinates.Replace(" ", "").Contains(position)).ToArray();
            if (found.Length == 0) Text(list, "Ничего не найдено");
            foreach (var (kind, title) in new[] { ("tiles", "Палуба"), ("structures", "Конструкции"), ("equipment", "Оборудование") })
            {
                var group = found.Where(p => p.Kind == kind).ToArray();
                if (group.Length == 0) continue;
                var header = Row();
                list.AddChild(header);
                var groupBox = new CheckBox { HorizontalExpand = true, ClipText = true, Disabled = !enabled, ToolTip = title };
                groupBox.Label.HorizontalExpand = true;
                groupBox.StyleBoxOverride = new StyleBoxFlat(Color.FromHex("#303C48"));
                groupBox.OnToggled += args => Toggle(group, args.Pressed);
                header.AddChild(groupBox);
                headers.Add((title, group, groupBox));
                var open = expanded.GetValueOrDefault(kind, group.Length <= 5 || needle.Length > 0 || _parkingRepairCell != null);
                Button(header, open ? "−" : "+", () =>
                {
                    expanded[kind] = !open;
                    FillList();
                }).ToolTip = "Свернуть или раскрыть группу";
                if (!open) continue;
                var limit = limits.GetValueOrDefault(kind, 60);
                foreach (var part in group.Take(limit))
                {
                    var box = new CheckBox { ClipText = true, HorizontalExpand = true, Margin = new Thickness(6, 0, 0, 0) };
                    box.Label.HorizontalExpand = true;
                    box.OnToggled += args => Toggle(new[] { part }, args.Pressed);
                    box.OnMouseEntered += _ => Highlight(part.Cell);
                    box.OnMouseExited += _ => Highlight(null);
                    rows.Add((part, box));
                    list.AddChild(box);
                }
                if (limit < group.Length)
                    Button(list, "Показать ещё", () => { limits[kind] = limit + 60; FillList(); });
            }
            scroll.VScrollTarget = 0;
            RefreshSelection();
        }

        void RefreshSelection()
        {
            chosen.Clear();
            chosen.UnionWith(working ? quoted : _parkingRepairSelected);
            automatic.Clear();
            if (!working)
            {
                foreach (var part in parts)
                    if (part.FloorId.Length > 0 && _parkingRepairSelected.Contains(part.Id) && chosen.Add(part.FloorId))
                        automatic.Add(part.FloorId);
            }
            foreach (var (title, group, box) in headers)
            {
                var count = group.Count(p => chosen.Contains(p.Id));
                box.Text = $"{title} · {count}/{group.Length}";
                box.Pressed = count == group.Length;
            }
            foreach (var (part, box) in rows)
            {
                var auto = automatic.Contains(part.Id);
                box.Pressed = chosen.Contains(part.Id);
                box.Disabled = !enabled || auto;
                box.Text = $"{part.Name} · {part.Coordinates}" + (auto ? " · авто" : "");
                box.ToolTip = auto ? "Палуба нужна для выбранных объектов" : $"{part.Name} · {part.Coordinates}";
            }
            summary.Text = parts.Length == 0 ? "" : $"{(working ? "В работе" : "Выбрано")} {chosen.Count} из {parts.Length}";
            added.Text = automatic.Count == 0 ? "" : $"Авто · палуба ×{automatic.Count}";
            added.ClipText = true;
            clear.Disabled = !enabled || chosen.Count == 0;
            calculate.Text = _parkingRepairQuoteVersion != null ? "Расчёт…" : "Рассчитать";
            calculate.Disabled = !enabled || chosen.Count == 0 || _parkingRepairQuoteVersion != null;
            all.Disabled = !enabled || parts.Length == 0 || _parkingRepairQuoteVersion != null;
            Highlight(null);
        }

        void Toggle(ParkingDamage[] entries, bool on)
        {
            if (!enabled) return;
            CloseParkingRepairConfirmation();
            _parkingRepairQuoteVersion = null;
            foreach (var part in entries)
            {
                if (on) _parkingRepairSelected.Add(part.Id);
                else _parkingRepairSelected.Remove(part.Id);
            }
            RefreshSelection();
        }

        void RequestQuote(bool everything)
        {
            if (!enabled || _parkingRepairQuoteVersion != null || _data.Object("repair").String("selectionVersion") != version)
                return;
            if (everything) Toggle(parts, true);
            if (chosen.Count == 0) return;
            CloseParkingRepairConfirmation();
            _parkingRepairPreviousToken = token;
            _parkingRepairQuoteVersion = version;
            RefreshSelection();
            var selection = new TguiData().String("selectionVersion", version);
            if (everything) selection.String("ranges", parts.Length == 1 ? "0" : "0-" + (parts.Length - 1));
            else selection.String("selected", string.Join('|', chosen));
            Send("repairQuote", selection);
        }
    }

    private void CloseParkingRepairConfirmation()
    {
        var window = _parkingRepairConfirmation;
        _parkingRepairConfirmation = null;
        window?.Close();
        window?.Dispose();
    }

    private static string RepairTime(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

    private void ShowParkingRepairConfirmation(NativeUiData repair, HashSet<string> chosen, ParkingDamage[] added)
    {
        CloseParkingRepairConfirmation();
        var window = _parkingRepairConfirmation = new FancyWindow
        {
            Title = "Подтверждение ремонта",
            MinSize = new Vector2(280, 190),
            SetSize = Vector2.Min(new Vector2(430, 390), Vector2.Max(new Vector2(280, 190), UserInterfaceManager.WindowRoot.Size - new Vector2(16))),
        };
        var body = Column();
        body.Margin = new Thickness(10);
        body.SeparationOverride = 8;
        var scroll = new ScrollContainer { HScrollEnabled = false };
        scroll.AddChild(body);
        window.ContentsContainer.AddChild(scroll);
        Text(body, $"К восстановлению · {chosen.Count}");
        if (added.Length > 0)
        {
            Text(body, $"Автоматически добавлена палуба · {added.Length}");
            var coordinates = string.Join(" ", added.Select(p => $"[{p.Coordinates}]"));
            if (added.Length <= 6)
                Text(body, coordinates);
            else
            {
                var positions = new ScrollContainer { HScrollEnabled = false, SetHeight = 52, HorizontalExpand = true };
                Text(positions, coordinates);
                body.AddChild(positions);
            }
        }
        long.TryParse(repair.String("credits"), out var credits);
        long.TryParse(repair.String("materials"), out var materials);
        Text(body, $"Материалы · {materials} кр.\nРаботы и комиссия верфи · {credits - materials} кр.");
        Text(body, "Способ оплаты");
        var group = new ButtonGroup();
        var standard = Payment($"{credits} кр. · Срок {RepairTime(repair.Int("seconds"))}");
        var instant = Payment($"{repair.String("coins")} LC · Мгновенно");
        Text(body, "Цена действует 2 минуты с момента расчёта.");
        var confirm = Button(body, "Подтвердить ремонт", Confirm, false);
        standard.OnToggled += _ => SelectCurrency();
        instant.OnToggled += _ => SelectCurrency();
        Button(body, "Отмена", CloseParkingRepairConfirmation);
        window.OnClose += () =>
        {
            if (_parkingRepairConfirmation == window) _parkingRepairConfirmation = null;
            window.Dispose();
        };
        window.OpenCentered();

        CheckBox Payment(string text)
        {
            var option = new CheckBox { Text = text, Group = group, StyleBoxOverride = new StyleBoxFlat(Color.FromHex("#303C48")), MinHeight = 30 };
            body.AddChild(option);
            return option;
        }

        void SelectCurrency()
        {
            confirm.Disabled = group.Pressed == null;
            standard.Label.FontColorOverride = standard.Pressed ? NativeParkingRepairPreview.Selected : Color.White;
            instant.Label.FontColorOverride = instant.Pressed ? NativeParkingRepairPreview.Selected : Color.White;
        }

        void Confirm()
        {
            if (_parkingRepairConfirmation != window || group.Pressed == null) return;
            var current = _data.Object("repair");
            if (current.String("ship") == repair.String("ship") && current.String("token") == repair.String("token") &&
                current.Bool("parked") && !current.Bool("working") && _data.Bool("id") && !_data.Bool("busy") &&
                chosen.SetEquals(current.String("selected").Split('|', StringSplitOptions.RemoveEmptyEntries)))
                Send("repairConfirm", new TguiData().String("token", repair.String("token")).Bool("coins", instant.Pressed));
            CloseParkingRepairConfirmation();
        }
    }

    protected override void ExitedTree()
    {
        CloseParkingRepairConfirmation();
        base.ExitedTree();
    }

    private sealed class RepairCountdown(long finishAt) : RichTextLabel
    {
        private int _seconds = -1;
        protected override void FrameUpdate(FrameEventArgs args)
        {
            base.FrameUpdate(args);
            var remaining = (int)Math.Ceiling(Math.Max(0, finishAt - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000d);
            if (remaining == _seconds) return;
            _seconds = remaining;
            SetMessage(FormattedMessage.FromUnformatted(remaining > 0
                ? $"Идёт ремонт · осталось {RepairTime(remaining)}" : "Завершаем ремонт…"));
        }
    }
}

internal sealed class ParkingRepairLayout : BoxContainer
{
    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var wide = availableSize.X >= 610;
        var direction = wide ? LayoutOrientation.Horizontal : LayoutOrientation.Vertical;
        if (Orientation != direction) Orientation = direction;
        if (ChildCount == 2)
        {
            var sidebar = GetChild(1);
            var width = wide ? 300 : 0;
            if (sidebar.MinWidth != width) sidebar.MinWidth = width;
            if (sidebar.HorizontalExpand == wide) sidebar.HorizontalExpand = !wide;
        }
        return base.MeasureOverride(availableSize);
    }
}
