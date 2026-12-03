using System.Linq;
using System.Numerics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleConsoleWindow
{
    private readonly IInputManager _weaponInput = IoCManager.Resolve<IInputManager>();
    private HashSet<NetEntity> _bindingWeapons = new();
    private DefaultWindow? _bindingWindow;
    private DefaultWindow? _pilotSettings;
    private NetEntity? _captureWeapon;
    private string? _pendingWeaponKey;
    private Label? _bindingKeyLabel;
    private Button? _bindingSave;
    public event Action<NetEntity?, string>? WeaponBindingRequested;

    public void RefreshWeaponBindings()
    {
        var current = CombatPanel.WeaponsList.Keys.ToHashSet();
        if (_bindingWeapons.SetEquals(current)) return;
        _bindingWeapons = current;
        WeaponBindingRequested?.Invoke(null, "");
    }

    public void SetWeaponBindings(Dictionary<NetEntity, string> bindings)
    {
        CombatPanel.SetKeyBindings(bindings);
        _publishTimer = 0;
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _weaponInput.FirstChanceOnKeyEvent += WeaponKey;
    }

    protected override void ExitedTree()
    {
        _weaponInput.FirstChanceOnKeyEvent -= WeaponKey;
        _bindingWindow?.Close();
        _pilotSettings?.Close();
        base.ExitedTree();
    }

    private bool WeaponKeyAllowed(Keyboard.Key key)
    {
        if (key <= Keyboard.Key.MouseButton9 || key is Keyboard.Key.Escape or Keyboard.Key.Tab or Keyboard.Key.Return
            or Keyboard.Key.BackSpace or Keyboard.Key.Control or Keyboard.Key.Shift or Keyboard.Key.Alt
            or Keyboard.Key.LSystem or Keyboard.Key.RSystem) return false;
        return !_weaponInput.AllBindings.Any(binding => binding.Function.FunctionName.StartsWith("Shuttle", StringComparison.Ordinal)
            && (binding.BaseKey == key || binding.Mod1 == key || binding.Mod2 == key || binding.Mod3 == key));
    }

    private void WeaponKey(KeyEventArgs args, KeyEventType type)
    {
        if (args.Handled || args.IsRepeat || type != KeyEventType.Down || !VisibleInTree) return;
        if (_bindingWindow is { IsOpen: true } popup && WeaponWindowAtFront(popup) && _captureWeapon != null)
        {
            if (args.Key <= Keyboard.Key.MouseButton9 || args.Key == Keyboard.Key.Tab) return;
            if (args.Key == Keyboard.Key.Escape) { popup.Close(); args.Handle(); return; }
            if (args.Key is Keyboard.Key.Shift or Keyboard.Key.Control or Keyboard.Key.Alt) return;
            args.Handle();
            var allowed = WeaponKeyAllowed(args.Key) && !args.Control && !args.Alt && !args.Shift && !args.System;
            _pendingWeaponKey = allowed ? args.Key.ToString() : null;
            _bindingKeyLabel!.Text = allowed ? "Клавиша: " + KeyLabel(_pendingWeaponKey!)
                : "Эта клавиша занята управлением или интерфейсом.";
            _bindingSave!.Disabled = !allowed;
            return;
        }
        if (!WeaponWindowAtFront(this) || _nativeConsole || _statusMode || _mode != ShuttleConsoleMode.Nav) return;
        if (WeaponPointer(args)) return;
        if (!WeaponKeyAllowed(args.Key) || args.Control || args.Alt || args.Shift || args.System) return;
        var focus = UserInterfaceManager.KeyboardFocused;
        if (focus != null)
        {
            var ours = false;
            for (Control? parent = focus; parent != null; parent = parent.Parent)
                if (parent == this) { ours = true; break; }
            if (!ours) return;
        }
        var key = args.Key.ToString();
        var group = CombatPanel.WeaponsList.Keys.Where(id => CombatPanel.WeaponKey(id) == key).ToArray();
        if (group.Length == 0) return;
        CombatPanel.ToggleWeapons(group);
        args.Handle();
        _publishTimer = 0;
    }

    private static string KeyLabel(string key) => key.StartsWith("Num", StringComparison.Ordinal) && key.Length == 4 ? key.Substring(3) : key;

    private void OpenWeaponKey(string? id)
    {
        if (_mode != ShuttleConsoleMode.Nav || _nativeConsole) return;
        var weapon = CombatPanel.WeaponsList.Keys.FirstOrDefault(entity => entity.ToString() == id);
        if (!CombatPanel.WeaponsList.TryGetValue(weapon, out var button) || button.Disabled) return;
        _bindingWindow?.Close();
        ((Content.Client._DeepLagoon.Shuttles.CombatShuttleNavControl) CombatRadar).StopFiring();
        var popup = new DefaultWindow { Title = "Горячая клавиша орудия", MinSize = new Vector2(360, 180) };
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 10 };
        body.AddChild(new Label { Text = button.Text });
        var current = CombatPanel.WeaponKey(weapon);
        body.AddChild(new Label { Text = "Назначено: " + (current.Length == 0 ? "нет" : KeyLabel(current)) });
        _bindingKeyLabel = new Label { Text = "Нажмите свободную клавишу." };
        body.AddChild(_bindingKeyLabel);
        var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 6 };
        _bindingSave = new Button { Text = "Назначить", Disabled = true };
        _bindingSave.OnPressed += _ => { if (_pendingWeaponKey != null) WeaponBindingRequested?.Invoke(weapon, _pendingWeaponKey); popup.Close(); };
        var clear = new Button { Text = "Удалить привязку", Disabled = current.Length == 0 };
        clear.OnPressed += _ => { WeaponBindingRequested?.Invoke(weapon, ""); popup.Close(); };
        var cancel = new Button { Text = "Отмена" };
        cancel.OnPressed += _ => popup.Close();
        row.AddChild(clear); row.AddChild(cancel); row.AddChild(_bindingSave); body.AddChild(row);
        popup.Contents.AddChild(body);
        _captureWeapon = weapon; _pendingWeaponKey = null; _bindingWindow = popup;
        popup.OnClose += () =>
        {
            _captureWeapon = null; _pendingWeaponKey = null; _bindingWindow = null; popup.Dispose();
            UserInterfaceManager.DeferAction(() =>
            {
                if (!Disposed && WeaponWindowAtFront(this) && !_nativeConsole) Tgui.Web.FocusInput();
            });
        };
        popup.OpenCentered();
    }
}
