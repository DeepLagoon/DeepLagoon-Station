using System.Globalization;
using System.Numerics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleConsoleWindow
{
    private readonly Dictionary<string, UIBox2> _weaponCardBounds = new();

    // The signed WebView's raw mouse path drops Shift/Ctrl flags. Hit-test
    // visible cards in native input, before CEF, so all chords use one owner.
    private void UpdateWeaponCardBounds(string? layout)
    {
        _weaponCardBounds.Clear();
        if (layout == null || layout.Length > 24000) return;
        var rows = layout.Split(';');
        if (rows.Length > 256) return;
        foreach (var row in rows)
        {
            var cells = row.Split(',');
            if (cells.Length != 5 || cells[0].Length > 32
                || !Number(cells[1], out var x) || !Number(cells[2], out var y)
                || !Number(cells[3], out var width) || !Number(cells[4], out var height)
                || x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > 1.0001f || y + height > 1.0001f) continue;
            _weaponCardBounds[cells[0]] = UIBox2.FromDimensions(new Vector2(x, y), new Vector2(width, height));
        }

        static bool Number(string text, out float value) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
    }

    private static bool WeaponWindowAtFront(BaseWindow window)
    {
        if (!window.IsOpen || !window.VisibleInTree || window.Parent == null) return false;
        // WindowRoot also contains decorative controls. BaseWindow.IsAtFront
        // treats those as blocking windows even though they cannot own input.
        for (var index = window.GetPositionInParent() + 1; index < window.Parent.ChildCount; index++)
            if (window.Parent.GetChild(index) is BaseWindow { VisibleInTree: true }) return false;
        return true;
    }

    private bool WeaponPointer(KeyEventArgs args)
    {
        if (args.Key is not (Keyboard.Key.MouseLeft or Keyboard.Key.MouseMiddle)
            || Tgui == null || Tgui.Web.Size.X <= 0 || Tgui.Web.Size.Y <= 0) return false;
        var pointer = _weaponInput.MouseScreenPosition;
        var inside = false;
        for (var hit = UserInterfaceManager.MouseGetControl(pointer); hit != null; hit = hit.Parent)
            if (hit == this) { inside = true; break; }
        if (!inside) return false;
        var local = pointer.Position / UIScale - Tgui.Web.GlobalPosition;
        return WeaponPointerAt(args, local / Tgui.Web.Size);
    }

    private bool WeaponPointerAt(KeyEventArgs args, Vector2 position)
    {
        if (args.Key is not (Keyboard.Key.MouseLeft or Keyboard.Key.MouseMiddle)) return false;
        foreach (var (id, bounds) in _weaponCardBounds)
        {
            if (!bounds.Contains(position)) continue;
            foreach (var (entity, button) in CombatPanel.WeaponsList)
            {
                if (entity.ToString() != id || button.Disabled) continue;
                if (args.Key == Keyboard.Key.MouseMiddle) OpenWeaponKey(id);
                else CombatPanel.ToggleWeaponSelection(entity, args.Shift, args.Control);
                if (args.Key == Keyboard.Key.MouseLeft) Tgui.Web.FocusInput();
                args.Handle();
                _publishTimer = 0;
                return true;
            }
        }
        return false;
    }
}
