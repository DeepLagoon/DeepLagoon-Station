using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using Content.Client.Eui;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Eui;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._DeepLagoon.Reconstruction;

public sealed partial class ReconstructionEui : BaseEui
{
    private readonly DefaultWindow _window = new() { Title = "Реконструкция событий", MinWidth = 860, MinHeight = 590, SetSize = new Vector2(1140, 780) };
    private readonly TraceMap _map = new() { HorizontalExpand = true, VerticalExpand = true, MinHeight = 210 };
    private readonly TraceTimeline _time = new() { HorizontalExpand = true, MinHeight = 68 };
    private readonly LineEdit _round = new() { MinWidth = 60, SetWidth = 70, PlaceHolder = "Раунд" };
    private readonly LineEdit _query = new() { HorizontalExpand = true, PlaceHolder = "Имя, логин, название или #ID" };
    private readonly LineEdit _seconds = new() { SetWidth = 48, Text = "30" }, _hours = new() { SetWidth = 48, Text = "24" };
    private readonly LineEdit _url = new() { Editable = false, HorizontalExpand = true, PlaceHolder = "Ссылка на фрагмент для участников Discord" };
    private readonly Label _clock = new(), _seat = new(), _title = new(), _hint = new(), _status = new();
    private readonly BoxContainer _feed = Column(2), _inventory = Column(2);
    private readonly TraceInventory _equipment = new() { Visible = false };
    private readonly ScrollContainer _contents;
    private readonly Button _backToFeed;
    private readonly Label _feedTitle = new() { Text = "События" };
    private TraceAction _feedMode;
    private readonly List<Button> _drive = new();
    private readonly BoxContainer _links = Row();
    private readonly Button _take, _share, _play;
    private TraceFrame _data = new();
    private int _page;
    private TraceRow[] _rows = [];
    private readonly RichTextLabel _detail = new() { HorizontalExpand = true };
    private static BoxContainer Column(int gap = 5) => new() { Orientation = BoxContainer.LayoutOrientation.Vertical, HorizontalExpand = true, SeparationOverride = gap };
    private static BoxContainer Row(params Control[] controls)
    {
        var box = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, HorizontalExpand = true, SeparationOverride = 5 };
        foreach (var c in controls) box.AddChild(c);
        return box;
    }
    private static ScrollContainer Scroll(Control body)
    {
        var s = new ScrollContainer { HScrollEnabled = false, VerticalExpand = true, HorizontalExpand = true };
        s.AddChild(body); return s;
    }
    private Button Btn(string label, Action click, bool restricted = true)
    {
        var b = new Button { Text = label };
        b.OnPressed += _ => click();
        if (restricted) _drive.Add(b);
        return b;
    }
    public ReconstructionEui()
    {
        var root = Column(6); root.VerticalExpand = true; _window.Contents.AddChild(root);
        _take = Btn("Управлять", () => Send(TraceAction.Take), false);
        root.AddChild(Row(new Label { Text = "Раунд" }, _round, Btn("Открыть", OpenRound), _query,
            Btn("Найти", () => Send(TraceAction.Search)), Btn("История", () => Send(TraceAction.History)),
            Btn("Ранее", () => Send(TraceAction.More)), Btn("К объекту", () => Send(TraceAction.Follow))));
        root.AddChild(Row(_seat, _take, Btn("Передать по логину", () => Send(TraceAction.Pass)), _status));
        _query.OnTextEntered += _ => Send(TraceAction.Search);
        _round.OnTextEntered += _ => OpenRound();
        var left = Column();
        left.VerticalExpand = true;
        left.AddChild(_map);
        left.AddChild(_time);
        _play = Btn("▶", () => Send(_data.Paused ? TraceAction.Play : TraceAction.Pause));
        left.AddChild(Row(Btn("−60", () => Step(-60)), Btn("−1", () => Step(-1)), _play, Btn("+1", () => Step(1)),
            Btn("+60", () => Step(60)), Btn("К концу", () => Seek(0)), _clock));
        var right = Column();
        right.SetWidth = TraceInventory.PanelWidth; right.HorizontalExpand = false; right.VerticalExpand = true;
        _equipment.Follow += Select;
        var contents = Column(0);
        contents.AddChild(_inventory);
        contents.AddChild(_equipment);
        _contents = Scroll(contents);
        _combat = Scroll(_battleFeed);
        _combatButton = Btn("Бой", () => ShowCombat(!_combat.Visible), false);
        _combatBack = Btn("Назад", RestoreCombat, false);
        _combatBack.Visible = false;
        _title.ClipText = true;
        _title.HorizontalExpand = true;
        right.AddChild(Row(_title, _combatBack, _combatButton));
        right.AddChild(_standard);
        _standard.VerticalExpand = true;
        _combat.Visible = false;
        right.AddChild(_combat);
        _standard.AddChild(_contents);
        _backToFeed = Btn("К ленте", () => Seek(_data.At));
        _backToFeed.Visible = false;
        _standard.AddChild(Row(_feedTitle, Btn("◀", () => Page(-1), false), Btn("▶", () => Page(1), false),
            Btn("В области", () => Send(TraceAction.Area)), _backToFeed));
        var feed = Scroll(_feed);
        feed.MinHeight = 60;
        _standard.AddChild(feed);
        _standard.AddChild(_links);
        var detail = Scroll(_detail);
        detail.ReturnMeasure = true;
        detail.VerticalExpand = false;
        detail.MaxHeight = 80;
        _standard.AddChild(detail);
        var body = Row(left, right); body.VerticalExpand = true; root.AddChild(body);
        _share = Btn("Создать ссылку", () => Send(TraceAction.Share));
        root.AddChild(Row(new Label { Text = "Последние" }, _seconds, new Label { Text = "с · радиус до 24 м" },
            Btn("Предпросмотр", () => Send(TraceAction.Preview)), Btn("К раунду", () => Send(TraceAction.Return)), new Label { Text = "Срок, ч" }, _hours, _share,
            Btn("Отозвать по ссылке", () => Send(TraceAction.Revoke))));
        root.AddChild(_url); root.AddChild(_hint);
        _map.Selected += id => Select(id);
        _map.PanState += Send;
        _map.Centered += (x, y) => { var q = Request(TraceAction.Pan); q.X = x; q.Y = y; Put(q); };
        _map.Zoom += radius => { var q = Request(TraceAction.Zoom); q.Radius = radius; Put(q); };
        _time.Seek += Seek;
        _window.OnClose += Closing;
    }
    public override void Opened() => _window.OpenCentered();
    public override void Closed() { _window.OnClose -= Closing; _window.Close(); }
    private void Closing() => SendMessage(new CloseEuiMessage());
    private TraceRequest Request(TraceAction action = TraceAction.Seek) => new(action)
    {
        Round = _data.Round, At = _data.At, Map = _data.Map, X = _data.X, Y = _data.Y, Radius = _data.Radius,
        Selected = _data.Selected, Query = _query.Text.Trim(),
        Seconds = int.TryParse(_seconds.Text, out var s) ? s : 0, Hours = int.TryParse(_hours.Text, out var h) ? h : 0,
    };
    private void Put(TraceRequest q)
    {
        if (!_data.CanDrive && q.Action != TraceAction.Take) return;
        SendMessage(q);
    }
    private void Send(TraceAction action)
    {
        var q = Request(action);
        if (action == TraceAction.Revoke && q.Query.Length == 0) q.Query = _url.Text;
        if (action == TraceAction.Share && q.Hours is < 1 or > 168) { _hint.Text = "Укажите срок от 1 до 168 часов."; return; }
        Put(q);
    }
    private void OpenRound()
    {
        if (int.TryParse(_round.Text, out var n) && n > 0) Put(new(TraceAction.Seek) { Round = n, Radius = 20 });
    }
    private void Step(int seconds) => Seek(Math.Clamp(_data.At + seconds * 1000L, _data.Start, _data.End));
    private void Seek(long at) { var q = Request(); q.At = at; Put(q); }
    private void Select(int id)
    {
        var q = Request(TraceAction.Follow); q.Selected = id; Put(q);
    }
    private static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).AddHours(3).ToString("dd.MM HH:mm:ss");
    private static string Short(string text, int max = 42) => text.Length > max ? text[..max] + "…" : text;
    private void Unpack(TraceFrame frame)
    {
        if (frame.Payload.Length == 0)
        {
            frame.Markers = _data.Markers;
            frame.Events = _data.Events;
            frame.Inventory = _data.Inventory;
            frame.InventoryIds = _data.InventoryIds;
            frame.Slots = _data.Slots;
            frame.Prototypes = _data.Prototypes;
            frame.MapEvents = _data.MapEvents;
            frame.Vitals = _data.Vitals;
            frame.CombatNames = _data.CombatNames;
            frame.Damage = _data.Damage;
            return;
        }

        using var buffer = new MemoryStream(frame.Payload);
        using var stream = new DeflateStream(buffer, CompressionMode.Decompress);
        using var r = new BinaryReader(stream);
        frame.Markers = new TraceMarker[r.ReadInt32()];
        for (var i = 0; i < frame.Markers.Length; i++)
            frame.Markers[i] = new(r.ReadInt32(), (TraceShape)r.ReadByte(), r.ReadSingle(), r.ReadSingle(),
                r.ReadSingle(), r.ReadString(), r.ReadInt32(), r.ReadInt32());
        frame.Events = ReadRows(r);
        frame.MapEvents = r.ReadBoolean() ? ReadRows(r) : null;
        frame.Inventory = new string[r.ReadInt32()];
        frame.InventoryIds = new int[frame.Inventory.Length];
        for (var i = 0; i < frame.Inventory.Length; i++)
        {
            frame.Inventory[i] = r.ReadString();
            frame.InventoryIds[i] = r.ReadInt32();
        }
        frame.Slots = new TraceSlot[r.ReadInt32()];
        for (var i = 0; i < frame.Slots.Length; i++)
            frame.Slots[i] = new(r.ReadInt32(), r.ReadInt32(), r.ReadString(), r.ReadString());
        var count = r.ReadInt32();
        frame.Prototypes = new();
        for (var i = 0; i < count; i++)
            frame.Prototypes[r.ReadInt32()] = r.ReadString();

        // Network frames arrive without initializers for these private collections.
        frame.Vitals = new();
        frame.CombatNames = new();
        frame.Damage = new();
        if (frame.Preview || stream.ReadByte() != 1) return;
        var vitals = r.ReadInt32();
        for (var i = 0; i < vitals; i++)
            frame.Vitals[r.ReadInt32()] = new(r.ReadInt32(), r.ReadInt32(), (Content.Shared.Mobs.MobState)r.ReadByte());
        var names = r.ReadInt32();
        for (var i = 0; i < names; i++)
            frame.CombatNames[r.ReadInt32()] = r.ReadString();
        foreach (var row in frame.Scene)
            if (row.Kind == TraceKind.Damage && r.ReadSingle() is var damage && float.IsFinite(damage))
                frame.Damage[row] = damage;
    }

    private static TraceRow[] ReadRows(BinaryReader r)
    {
        var rows = new TraceRow[r.ReadInt32()];
        for (var i = 0; i < rows.Length; i++)
            rows[i] = new(r.ReadInt64(), r.ReadUInt32(), (TraceKind)r.ReadByte(), r.ReadInt32(),
                r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadSingle(), r.ReadSingle(),
                r.ReadSingle(), r.ReadSingle(), r.ReadString(), r.ReadInt64(), r.ReadInt64());
        return rows;
    }

    public override void HandleState(EuiStateBase state)
    {
        if (state is not TraceFrame f) return;
        Unpack(f);
        var reuse = ReferenceEquals(_data.Events, f.Events) && _data.CanDrive == f.CanDrive;
        var firstScene = _data.Round != f.Round || _data.End == 0;
        if (_data.Round != f.Round) _round.Text = f.Round.ToString();
        _data = f; _map.Frame = f; _time.Frame = f;
        _clock.Text = $"{Time(f.At)}.{f.At % 1000:000} МСК";
        _status.Text = f.Inspecting ? "Осмотр · верните цель в центр или нажмите «К объекту»" :
            $"Карта {f.Map} · {f.Radius} м · {f.Status}";
        _seat.Text = f.CanDrive ? $"Вы ведущий · {Short(f.Viewers, 30)}" : f.Leader.Length == 0 ? "Управление свободно" : $"Ведущий {f.Leader} · просмотр";
        _seat.ToolTip = f.Viewers;
        _take.Visible = f.Leader.Length == 0;
        foreach (var b in _drive) b.Disabled = !f.CanDrive;
        _share.Disabled = !f.CanDrive || !f.Preview;
        _play.Text = f.Paused ? "▶" : "Ⅱ";
        _play.ToolTip = f.Paused ? "Продолжить воспроизведение" : "Поставить воспроизведение на паузу";
        _url.Text = f.ShareUrl;
        _hint.Text = Short((f.Truncated ? "Часть данных скрыта. Приблизьте карту. " : "") + f.Notice, 116);
        _hint.ToolTip = f.Notice;
        _title.Text = f.Selected == 0 && !f.Preview ? "Выберите объект на карте" : Short(f.Selection);
        _title.ToolTip = f.Selection;
        if (_data.Preview || !f.CanDrive) _links.RemoveAllChildren();
        if (!reuse) UpdateCombat(f, firstScene);
        if (reuse) return;
        _equipment.Visible = f.SelectedShape is TraceShape.Person or TraceShape.Body;
        _inventory.Visible = !_equipment.Visible;
        // Fit all six equipment rows before sharing spare space with the event feed.
        _contents.Visible = _equipment.Visible || f.Inventory.Length > 0;
        _contents.ReturnMeasure = _equipment.Visible;
        _contents.VerticalExpand = !_equipment.Visible;
        _contents.MaxHeight = _equipment.Visible ? 310 : float.PositiveInfinity;
        _equipment.UpdateFrame(f);
        _inventory.RemoveAllChildren();
        for (var i = 0; _inventory.Visible && i < f.Inventory.Length; i++)
        {
            var id = i < f.InventoryIds.Length ? f.InventoryIds[i] : 0;
            var b = Btn(Short(f.Inventory[i]), () => Select(id), false);
            b.ToolTip = f.Inventory[i]; b.Disabled = id == 0 || !f.CanDrive; _inventory.AddChild(b);
        }
        // Keep the query and its pagination usable while scene frames advance behind it.
        if (_backToFeed.Visible && f.Action is TraceAction.Advance or TraceAction.Zoom or TraceAction.Pan)
            return;
        _feedMode = f.Action;
        _backToFeed.Visible = f.MapEvents != null;
        _feedTitle.Text = _feedMode == TraceAction.Search ? "Поиск" : _backToFeed.Visible ? "История" : "События";
        _rows = f.Events.Where(e => e.Kind != TraceKind.Move).ToArray();
        _page = 0; Page(0);
    }
    private void Related(TraceRow row)
    {
        _links.RemoveAllChildren();
        if (!_data.CanDrive || _data.Preview) return;
        void Link(string label, long id)
        {
            if (id <= 0) return;
            var button = Btn(label, () =>
            {
                var query = Request(TraceAction.Chain);
                query.Link = id;
                Put(query);
            }, false);
            button.ToolTip = $"Связанные события #{id}";
            _links.AddChild(button);
        }
        foreach (var id in new[] { row.Actor, row.Subject, row.Target, row.Source }.Where(x => x > 0).Distinct())
            _links.AddChild(Btn($"#{id}", () => Select(id), false));
        Link("Цепь", row.Link);
        Link("Группа", row.Related);
    }
    private void Page(int step)
    {
        _page = Math.Clamp(_page + step, 0, Math.Max(0, (_rows.Length - 1) / 18));
        _feed.RemoveAllChildren();
        foreach (var row in _rows.Skip(_page * 18).Take(18))
        {
            var text = $"{Time(row.Time)} · {Title(row.Kind)}   #{row.Subject}" + (row.Actor > 0 ? $" от #{row.Actor}" : "") +
                (row.Target > 0 ? $" → #{row.Target}" : "") + (row.Source > 0 ? $" · источник #{row.Source}" : "") +
                $" · тик {row.Tick}" + (row.Link != 0 ? $" · связь {row.Link}/{row.Related}" : "") + "\n" + row.Text;
            var b = Btn(Short($"{Time(row.Time)[6..]} {Title(row.Kind)} {row.Text}", 39), () =>
            {
                _detail.SetMessage(text);
                Related(row);
                if (!_data.CanDrive || _data.Preview) return;
                var q = Request(); q.At = row.Time; q.Selected = row.Subject != 0 ? row.Subject : row.Actor;
                if (_feedMode == TraceAction.Search)
                {
                    q.At = Math.Max(row.Time, _data.At);
                    q.Action = TraceAction.Follow;
                    Put(q);
                    return;
                }
                if (row.Map != 0 && row.Kind is not (TraceKind.Spawn or TraceKind.Relocate or TraceKind.Grid))
                { q.Map = row.Map; q.X = row.X; q.Y = row.Y; }
                else q.Action = TraceAction.Follow;
                Put(q);
            }, false);
            b.ToolTip = Short(text, 1024); _feed.AddChild(b);
        }
    }
    private static string Title(TraceKind kind) => kind switch
    {
        TraceKind.Vitals => "Здоровье",
        TraceKind.Shot => "Выстрел",
        TraceKind.ShotAttempt => "Команда огня",
        TraceKind.ShotDenied => "Отказ",
        TraceKind.FlightSegment => "Путь снаряда по точкам", TraceKind.Projectile => "Снаряд",
        TraceKind.Ray => "Луч",
        TraceKind.Impact => "Попадание",
        TraceKind.ShotEnd => "Итог",
        TraceKind.Turn => "Манёвр",
        TraceKind.Pierce => "Пробитие",
        TraceKind.Reflect => "Отражение",
        TraceKind.Explosion => "Взрыв",
        TraceKind.BlastHit => "Поражение",
        TraceKind.Damage => "Урон",
        TraceKind.Pickup => "Взял",
        TraceKind.Drop => "Бросил",
        TraceKind.Insert => "Поместил",
        TraceKind.Remove => "Извлёк",
        TraceKind.Stack => "Стопка",
        TraceKind.Split => "Разделение",
        TraceKind.Merge => "Объединение",
        TraceKind.Craft => "Производство",
        TraceKind.Consume => "Расход",
        TraceKind.Ammo => "Боезапас",
        TraceKind.Open => "Открытие",
        TraceKind.Close => "Закрытие",
        TraceKind.Refusal => "Отказ",
        TraceKind.Action => "Действие",
        TraceKind.Chat => "Чат",
        TraceKind.Document => "Документ",
        TraceKind.Announcement => "Объявление",
        TraceKind.Market => "Рынок",
        TraceKind.Order => "Заказ",
        TraceKind.Dispense => "Выдача",
        TraceKind.Payment => "Оплата",
        TraceKind.Refund => "Возврат",
        TraceKind.Store => "Хранение",
        TraceKind.Restore => "Загрузка",
        TraceKind.Transfer => "Передача",
        TraceKind.Spawn => "Объект",
        TraceKind.End => "Удаление",
        TraceKind.Grid => "Грид",
        TraceKind.Door => "Дверь",
        TraceKind.Origin => "Источник",
        TraceKind.Alias => "Восстановление",
        TraceKind.Relocate => "Перемещение",
        TraceKind.Detach => "Выход",
        TraceKind.Attach => "Управление",
        TraceKind.Gap => "Пробел",
        TraceKind.Resume => "Возобновление",
        _ => "Событие"
    };
}
