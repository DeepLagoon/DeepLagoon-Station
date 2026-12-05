using Content.Shared._DeepLagoon.Medical;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using System.Linq;

namespace Content.Client._DeepLagoon.Medical;

public sealed class DeepLagoonAutodocBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DeepLagoonAutodocWindow? _window;
    private Label _status = default!;
    private BoxContainer _editor = default!;
    private BoxContainer _options = default!;
    private BoxContainer _queue = default!;
    private Button _start = default!;
    private Button _automatic = default!;
    private Button _stop = default!;
    private readonly List<int> _selected = new();
    private DeepLagoonAutodocUiState? _state;

    protected override void Open()
    {
        base.Open();
        _window = new DeepLagoonAutodocWindow();
        var layout = _window.Layout;
        _status = new Label { Text = Loc.GetString("dl-autodoc-no-patient") };
        layout.AddChild(_status);
        var refresh = new Button { Text = Loc.GetString("dl-autodoc-refresh") };
        refresh.OnPressed += _ => SendMessage(new DeepLagoonAutodocRefreshMessage());
        layout.AddChild(refresh);
        var storage = new Button { Text = Loc.GetString("dl-autodoc-open-storage") };
        storage.OnPressed += _ => SendMessage(new DeepLagoonAutodocStorageMessage());
        layout.AddChild(storage);
        _editor = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 8, VerticalExpand = true };
        layout.AddChild(_editor);
        _options = AddList(_editor, "dl-autodoc-available");
        _queue = AddList(_editor, "dl-autodoc-queue");
        _window.ExecutionPanel.SetPositionLast();
        _start = new Button { Text = Loc.GetString("dl-autodoc-run-queue"), Disabled = true };
        _start.OnPressed += _ => { if (_state is { } state) SendMessage(new DeepLagoonAutodocRunMessage(state.Revision, _selected.ToArray())); };
        layout.AddChild(_start);
        _automatic = new Button { Text = Loc.GetString("dl-autodoc-start"), Disabled = true };
        _automatic.OnPressed += _ => { if (_state is { } state) SendMessage(new DeepLagoonAutodocRunMessage(state.Revision, Array.Empty<int>(), true)); };
        layout.AddChild(_automatic);
        _stop = new Button { Text = Loc.GetString("dl-autodoc-stop"), Disabled = true };
        _stop.OnPressed += _ => SendMessage(new DeepLagoonAutodocStopMessage());
        layout.AddChild(_stop);
        _window.OnClose += () => Close();
        _window.OpenCentered();
        Draw();
        SendMessage(new DeepLagoonAutodocRefreshMessage());
    }

    private static BoxContainer AddList(BoxContainer columns, string label)
    {
        var col = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, HorizontalExpand = true, MinWidth = 320 };
        columns.AddChild(col);
        col.AddChild(new Label { Text = Loc.GetString(label) });
        var scroll = new ScrollContainer { VerticalExpand = true, MinHeight = 260 };
        col.AddChild(scroll);
        var list = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 2 };
        scroll.AddChild(list);
        return list;
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is not DeepLagoonAutodocUiState data)
            return;
        if (_state?.Revision != data.Revision)
            _selected.Clear();
        _state = data;
        Draw();
    }

    private void Draw()
    {
        if (_window == null || _state is not { } state)
            return;
        _status.Text = state.Status;
        _editor.Visible = !state.Busy;
        _window.ShowProgress(state.Progress);
        _options.RemoveAllChildren();
        _queue.RemoveAllChildren();
        for (var i = 0; i < state.Choices.Length; i++)
        {
            var index = i;
            var button = new Button { Text = state.Choices[i], Disabled = state.Busy || _selected.Contains(i) || _selected.Count >= 24 };
            button.OnPressed += _ => { if (!_selected.Contains(index) && _selected.Count < 24) { _selected.Add(index); Draw(); } };
            _options.AddChild(button);
        }
        foreach (var i in _selected)
        {
            var index = i;
            var button = new Button { Text = "− " + state.Choices[i] };
            button.OnPressed += _ => { _selected.Remove(index); Draw(); };
            _queue.AddChild(button);
        }
        _start.Disabled = state.Busy || !state.Ready || _selected.Count == 0;
        _automatic.Disabled = state.Busy || !state.Ready;
        _stop.Disabled = !state.Busy;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _window?.Dispose();
    }
}
