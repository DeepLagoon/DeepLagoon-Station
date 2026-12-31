using System.Linq;
using Content.Shared._DeepLagoon.Performance;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._DeepLagoon.Diagnostics;

public sealed partial class PerformanceMonitorEui
{
    private PerformanceWorldSnapshot? _world;
    private BoxContainer _worldRows = default!;
    private RichTextLabel _worldInfo = default!, _worldPhysics = default!;
    private OptionButton _worldGroup = default!, _worldOrder = default!;

    private void AddWorldTab()
    {
        var tab = Tab("Состав ECS");
        _worldPhysics = Text("Ожидание данных физики.");
        tab.AddChild(_worldPhysics);
        tab.AddChild(Chart("Физика · число тел и пар", ["Бодрствуют", "Активные пары", "Спящие пары"],
            [Color.Cyan, Color.Orange, Color.LimeGreen], [s => s.AwakeBodies, s => s.ActiveContacts, s => s.DormantContacts]));
        _worldInfo = Text("Идёт первый подсчёт.");
        tab.AddChild(_worldInfo);
        var tools = Row();
        _worldGroup = Choice("Карты", "Гриды", "Прототипы");
        _worldOrder = Choice("Численность", "Прирост", "Убыль", "Контакты", "Бодрствуют", "Отложено");
        tools.AddChild(_worldGroup);
        tools.AddChild(_worldOrder);
        tab.AddChild(tools);
        _worldRows = Column(4);
        tab.AddChild(_worldRows);

        OptionButton Choice(params string[] labels)
        {
            var choice = new OptionButton { HorizontalExpand = true };
            foreach (var label in labels) choice.AddItem(label);
            choice.OnItemSelected += e => { choice.SelectId(e.Id); RenderWorld(); };
            return choice;
        }
    }

    private void UpdateWorld(PerformanceMonitorState data)
    {
        var current = _samples.LastOrDefault();
        static string Count(int? value) => value?.ToString("N0") ?? "—";
        _worldPhysics.SetMessage($"Бодрствуют {Count(current?.AwakeBodies)} тел · активные пары {Count(current?.ActiveContacts)} · спящие пары {Count(current?.DormantContacts)}");
        if (data.WorldUnchanged && !data.ResetHistory && _world != null)
            return;
        _world = data.World;
        RenderWorld();
    }

    private void RenderWorld()
    {
        _worldRows.DisposeAllChildren();
        if (_world == null)
        {
            _worldInfo.SetMessage(_lastState?.Historical == true
                ? "К этому моменту в журнале нет среза состава мира."
                : "Ожидание первого среза. Обход мира идёт по частям.");
            return;
        }

        var group = _worldGroup.SelectedId switch { 1 => _world.Grids, 2 => _world.Prototypes, _ => _world.Maps };
        var comparison = _world.Previous is { } previous && !group.Limited && group.Rows.Any(r => r.Change != null)
            ? "Изменение с " + Date(previous) + " МСК." : "Нет полного предыдущего среза для сравнения.";
        _worldInfo.SetMessage($"{Date(_world.Finished)} МСК · {comparison}\n" +
            $"Обход занял {Duration(_world.Finished - _world.Started)}. Учтено {_world.Counted:N0} сущностей, за время обхода в мире было {_world.AtStart:N0} → {_world.AtEnd:N0}.\n" +
            $"Показаны лидеры из {group.Total:N0} групп. Пара учитывается у каждого из двух тел." +
            (group.Limited ? " Достигнут предел числа групп, данные неполные." : ""));

        var rows = _worldOrder.SelectedId switch
        {
            1 => group.Rows.Where(r => r.Change > 0).OrderByDescending(r => r.Change),
            2 => group.Rows.Where(r => r.Change < 0).OrderBy(r => r.Change),
            3 => group.Rows.Where(r => r.ContactEnds > 0).OrderByDescending(r => r.ContactEnds),
            4 => group.Rows.Where(r => r.Awake > 0).OrderByDescending(r => r.Awake),
            5 => group.Rows.Where(r => r.Deferred != null).OrderByDescending(r => r.Entities),
            _ => group.Rows.Where(r => r.Entities > 0).OrderByDescending(r => r.Entities),
        };
        var index = 0;
        foreach (var item in rows.Take(8))
        {
            var body = Column(2);
            var header = Row();
            header.AddChild(Value(item.Name, Color.Cyan));
            var delta = item.Change is { } change ? change.ToString("+0;-0;0") : "—";
            header.AddChild(new Label { Text = $"ECS {item.Entities:N0}   Δ {delta}" });
            body.AddChild(header);
            body.AddChild(Text($"Физических тел {item.Physics:N0} · бодрствуют {item.Awake:N0} · связей {item.ContactEnds:N0}"));
            if (item.Deferred is { } reason)
                body.AddChild(Text("Удаление отложено · " + (reason == "player_ship_or_inbound_flight"
                    ? "игрок, защищённый корабль или ожидаемый прилёт" : reason)));
            _worldRows.AddChild(Section("", body, index++ % 2 == 0 ? "#1B2733" : "#202F3B"));
        }
        if (index == 0)
            _worldRows.AddChild(Text(_worldOrder.SelectedId == 5 && _worldGroup.SelectedId == 2
                ? "Причины отсрочки указаны на картах и гридах." : "В этом срезе нет подходящих строк."));
    }
}
