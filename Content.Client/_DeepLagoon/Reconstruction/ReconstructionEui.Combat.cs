using System.Linq;
using Content.Shared._DeepLagoon.Reconstruction;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._DeepLagoon.Reconstruction;

public sealed partial class ReconstructionEui
{
    private readonly BoxContainer _standard = Column(), _battleFeed = Column(4);
    private readonly ScrollContainer _combat;
    private readonly Button _combatButton, _combatBack;
    private readonly HashSet<long> _expanded = new();
    private TraceRequest? _returnTo;
    private int _shotCount;

    private static string Stamp(long at) =>
        DateTimeOffset.FromUnixTimeMilliseconds(at).AddHours(3).ToString("HH:mm:ss.fff");

    private void UpdateCombat(TraceFrame frame, bool first)
    {
        if (first || frame.Preview)
        {
            _expanded.Clear();
            _returnTo = null;
        }
        _shotCount = _map.Combat.Bursts.Sum(b => b.Shots.Count(s => s.Recorded));
        _combatButton.Visible = !frame.Preview;
        var query = frame.Action is TraceAction.Search or TraceAction.History or TraceAction.Chain or TraceAction.More or TraceAction.Area;
        var show = first ? _map.Combat.Bursts.Count > 0 : _combat.Visible;
        ShowCombat(show && !query && !frame.Preview);
    }

    private void ShowCombat(bool show)
    {
        _combat.Visible = show;
        _standard.Visible = !show;
        _combatButton.Text = show ? "События и вещи" : $"Бой · {_shotCount}";
        _combatBack.Visible = show && _returnTo != null && _data.CanDrive;
        _battleFeed.RemoveAllChildren();
        if (!show) return;

        var combat = _map.Combat;
        _battleFeed.AddChild(new Label
        {
            Text = $"Огонь за 10 с   ·   выстрелов {_shotCount}" + (_data.Truncated ? "   ·   неполный кадр" : ""),
            ToolTip = "В скобках указано число событий. Σ — суммарный урон по цели. Нажмите на строку для перехода.",
            FontColorOverride = Color.FromHex("#A2C0D4")
        });
        if (combat.Bursts.Count == 0)
            _battleFeed.AddChild(new Label { Text = "В этом интервале нет записей о стрельбе." });

        foreach (var burst in combat.Bursts)
        {
            var shot = burst.First;
            var id = shot.First.Link;
            var many = burst.Shots.Count > 1;
            var expanded = many && _expanded.Contains(id);
            var actor = combat.Name(shot.First.Actor);
            var gun = combat.Name(shot.Weapon);
            var title = $"{Stamp(shot.First.Time)}   {actor} · {gun}";
            var button = Btn(many ? $"{(expanded ? "−" : "+")} {burst.Shots.Count}    {title}" : title, () =>
            {
                if (!many) { Jump(shot.First, shot.First.Actor); return; }
                if (!_expanded.Add(id)) _expanded.Remove(id);
                ShowCombat(true);
            }, false);
            button.TextAlign = Label.AlignMode.Left;
            button.ClipText = true;
            button.ToolTip = $"{title} #{shot.Weapon}\n" + (many ? "Развернуть или свернуть очередь" : "Перейти к событию");
            button.Disabled = !many && !_data.CanDrive;
            _battleFeed.AddChild(button);
            if (!many || expanded)
            {
                foreach (var item in burst.Shots) AddShot(combat, item, many);
                continue;
            }

            var contacts = burst.Shots.SelectMany(s => s.Contacts);
            foreach (var group in contacts.GroupBy(c => (c.Row.Target, c.Row.Kind)))
            {
                var first = group.First();
                var result = Describe(first.Row.Kind, group.All(c => c.Amount.HasValue)
                    ? group.Sum(c => c.Amount!.Value) : null);
                var count = group.Count() > 1 ? $" ({group.Count()})" : "";
                if (group.Count() > 1 && first.Row.Kind == TraceKind.Damage)
                    result = $"Σ {result}";
                AddResult($"{Short(actor, 15)} → {Short(combat.Name(group.Key.Target), 16)}  {result}{count}", first);
            }
            var misses = burst.Shots.Count(s => s.Miss);
            var pending = burst.Shots.Count(s => !s.Miss && s.Contacts.Count == 0);
            if (misses + pending > 0)
                _battleFeed.AddChild(new Label { Text = $"Промахи {misses}   ·   без результата {pending}" });
        }
    }

    private void AddShot(TraceCombat combat, TraceCombat.Shot shot, bool showTime)
    {
        var actor = combat.Name(shot.First.Actor);
        if (showTime)
        {
            var start = Btn($"{Stamp(shot.First.Time)}   Выстрел  #{shot.First.Link}",
                () => Jump(shot.First, shot.First.Actor), false);
            start.Disabled = !_data.CanDrive;
            _battleFeed.AddChild(start);
        }
        if (!shot.Recorded)
            _battleFeed.AddChild(new Label { Text = "Начало выстрела вне кадра" });
        if (shot.Contacts.Count == 0)
            _battleFeed.AddChild(new Label { Text = shot.Outcome });
        foreach (var c in shot.Contacts)
            AddResult($"{Short(actor, 15)} → {Short(combat.Name(c.Row.Target), 16)}   {Describe(c.Row.Kind, c.Amount)}", c);
    }

    private static string Describe(TraceKind kind, float? amount) => kind switch
    {
        TraceKind.Reflect => "отражение",
        TraceKind.Damage when amount is > 0 => $"−{amount:0.##}",
        TraceKind.Damage when amount == 0 => "0 урона",
        TraceKind.Pierce => "пробитие",
        _ => "контакт"
    };

    private void AddResult(string text, TraceCombat.Contact contact)
    {
        var r = contact.Row;
        var combat = _map.Combat;
        var button = Btn(text, () => Jump(r, r.Target), false);
        button.TextAlign = Label.AlignMode.Left;
        button.ClipText = true;
        button.Disabled = !_data.CanDrive;
        button.Label.FontColorOverride = Color.FromHex(r.Kind == TraceKind.Reflect ? "#CCABFF" :
            contact.Amount is > 0 ? "#FFA19A" : "#FFD17B");
        button.ToolTip = $"{Stamp(r.Time)} · {combat.Name(r.Actor)} #{r.Actor} → {combat.Name(r.Target)} #{r.Target}\n" +
            $"{combat.Name(r.Source)} #{r.Source} · снаряд #{r.Subject} · выстрел #{r.Link}\n" +
            $"{Describe(r.Kind, contact.Amount)} · перейти к контакту";
        _battleFeed.AddChild(button);
    }

    private void Jump(TraceRow row, int focus)
    {
        if (!_data.CanDrive || _data.Preview) return;
        _returnTo ??= Request(TraceAction.InspectShot);
        var q = Request(TraceAction.InspectShot);
        q.Selected = focus;
        q.At = row.Time;
        if (row.Map > 0) { q.Map = row.Map; q.X = row.X; q.Y = row.Y; }
        Put(q);
    }

    private void RestoreCombat()
    {
        if (_returnTo == null) return;
        Put(_returnTo);
        _returnTo = null;
    }
}
