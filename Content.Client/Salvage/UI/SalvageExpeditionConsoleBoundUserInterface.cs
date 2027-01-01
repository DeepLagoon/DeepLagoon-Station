using Content.Client._DeepLagoon.Voyages;
using Content.Shared.Salvage.Expeditions;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client.Salvage.UI;

[UsedImplicitly]
public sealed class SalvageExpeditionConsoleBoundUserInterface : BoundUserInterface
{
    [ViewVariables]
    private SalvageExpeditionWindow? _window;
    private SectorExpeditionWindow? _sectorWindow;

    public SalvageExpeditionConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (!IsOpened || state is not SalvageExpeditionConsoleState current)
            return;

        if (current.SectorMode)
        {
            if (_sectorWindow != null)
                return;

            // Swapping the view must not close the underlying server UI session.
            if (_window != null)
            {
                _window.OnClose -= Close;
                _window.Close();
            }

            _sectorWindow = EntMan.System<SectorExpeditionUiSystem>().Open(Owner);
            _sectorWindow.OnClose += Close;
            return;
        }

        CloseSectorWindow();
        if (_window == null)
        {
            _window = this.CreateWindowCenteredLeft<SalvageExpeditionWindow>();
            _window.Title = Loc.GetString("salvage-expedition-window-title");
            _window.ClaimMission += index => SendMessage(new ClaimSalvageMessage { Index = index });
            _window.FinishMission += () => SendMessage(new FinishSalvageMessage());
        }
        else if (!_window.IsOpen)
        {
            _window.OnClose += Close;
            _window.OpenCenteredLeft();
        }

        _window.UpdateState(current);
    }

    private void CloseSectorWindow()
    {
        if (_sectorWindow == null)
            return;

        _sectorWindow.OnClose -= Close;
        var ui = EntMan.System<SectorExpeditionUiSystem>();
        if (ui.Window == _sectorWindow)
            ui.Close();
        _sectorWindow = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            CloseSectorWindow();
        base.Dispose(disposing);
    }
}
