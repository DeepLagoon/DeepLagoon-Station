using Content.Shared._DeepLagoon.Mech;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._DeepLagoon.Mech;

public sealed class RipleyEngineeringBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DefaultWindow? _window;
    private Label? _current;
    private Label? _status;
    private BoxContainer? _choices;
    private RipleyEngineeringUiState? _state;

    protected override void Open()
    {
        base.Open();
        _window = new DefaultWindow
        {
            Title = Loc.GetString("ripley-engineering-window-title"),
            MinWidth = 290,
        };
        var layout = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            Margin = new Thickness(10),
            SeparationOverride = 6,
        };
        _current = new Label { Text = Loc.GetString("ripley-engineering-loading") };
        _status = new Label { Visible = false };
        _choices = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 4 };
        layout.AddChild(_current);
        layout.AddChild(_status);
        layout.AddChild(_choices);
        _window.Contents.AddChild(layout);
        _window.OnClose += HandleWindowClosed;
        _window.OpenCentered();
        Draw();
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is not RipleyEngineeringUiState data)
            return;

        _state = data;
        Draw();
    }

    private void Draw()
    {
        if (_state is not { } state || _current == null || _status == null || _choices == null)
            return;

        var mode = state.CurrentMode < state.ModeNames.Length
            ? Loc.GetString(state.ModeNames[state.CurrentMode])
            : Loc.GetString("ripley-engineering-unknown-tool");
        _current.Text = Loc.GetString("ripley-engineering-mode", ("tool", mode));
        _status.Visible = !state.Powered || state.Busy;
        _status.Text = Loc.GetString(!state.Powered ? "ripley-engineering-no-power" : "ripley-engineering-mode-busy");
        _choices.RemoveAllChildren();
        for (uint index = 0; index < state.ModeNames.Length; index++)
        {
            var chosen = index;
            var name = Loc.GetString(state.ModeNames[index]);
            var active = chosen == state.CurrentMode;
            var button = new Button
            {
                Text = active ? Loc.GetString("ripley-engineering-active-choice", ("tool", name)) : name,
                Disabled = active || !state.Powered || state.Busy,
                HorizontalExpand = true,
            };
            button.OnPressed += _ => SendMessage(new RipleyEngineeringSelectModeMessage(state.Clamp, chosen));
            _choices.AddChild(button);
        }
    }

    private void HandleWindowClosed() => Close();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _window != null)
        {
            _window.OnClose -= HandleWindowClosed;
            _window.Dispose();
            _window = null;
        }

        base.Dispose(disposing);
    }
}
