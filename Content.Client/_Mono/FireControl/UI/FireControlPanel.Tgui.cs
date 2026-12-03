using Content.Shared._Mono.FireControl;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Timing;
using System.Linq;
using Content.Client._DeepLagoon.WebUI;

namespace Content.Client._Mono.FireControl.UI;

public sealed partial class FireControlPanel
{
    public void SynchronizeRadarControls()
    {
        IFFToggle.Pressed = _radar.ShowIFF;
        IFFDetailedToggle.Pressed = _radar.ShowIFFDetailed;
        DockToggle.Pressed = _radar.ShowDocks;
    }

    [Dependency] private IGameTiming _reloadTiming = default!;
    private readonly Dictionary<NetEntity, FireControllableEntry> _weaponStates = new();
    private Dictionary<NetEntity, string> _keyBindings = new();
    public void SetKeyBindings(Dictionary<NetEntity, string> bindings) => _keyBindings = bindings;
    public string WeaponKey(NetEntity entity) => _keyBindings.GetValueOrDefault(entity, "");

    public void ToggleWeaponSelection(NetEntity target, bool shift, bool control)
    {
        if (!WeaponsList.ContainsKey(target)) return;
        ToggleWeapons(shift && control ? WeaponsList.Keys : shift && _weaponTypes.TryGetValue(target, out var type)
            ? WeaponsList.Keys.Where(id => _weaponTypes.GetValueOrDefault(id) == type) : new[] { target });
    }

    public void ClearWeapons()
    {
        _currentState = null;
        _weaponStates.Clear(); _weaponTypes.Clear(); WeaponsList.Clear();
        ControllablesBox.DisposeAllChildren();
        _radar.UpdateSelectedWeapons(new HashSet<NetEntity>());
    }

    public void ToggleWeapons(IEnumerable<NetEntity> entities)
    {
        var buttons = entities.Where(WeaponsList.ContainsKey).Select(id => WeaponsList[id]).Where(b => !b.Disabled).ToArray();
        if (buttons.Length == 0) return;
        var pressed = !buttons.All(b => b.Pressed);
        foreach (var button in buttons) button.Pressed = pressed;
        _radar.UpdateSelectedWeapons(WeaponsList.Where(pair => pair.Value.Pressed).Select(pair => pair.Key).ToHashSet());
        OnWeaponSelectionChanged?.Invoke();
        UpdateAllWeaponButtonTexts();
    }

    private TguiData WeaponState(NetEntity entity, Robust.Client.UserInterface.Controls.Button button)
    {
        _weaponStates.TryGetValue(entity, out var entry);
        var next = entry.NextFire;
        var duration = entry.ReloadDuration;
        if (_entityManager.TryGetComponent<GunComponent>(_entityManager.GetEntity(entity), out var gun))
        {
            next = gun.NextFire;
            duration = gun.FireRateModified > 0 ? 1f / gun.FireRateModified : duration;
        }
        var remaining = Math.Max(0d, (next - _reloadTiming.CurTime).TotalSeconds);
        var progress = duration > 0 ? Math.Clamp(1d - remaining / duration, 0d, 1d) : 1d;
        var key = WeaponKey(entity);
        var images = TguiSpriteImages.Shared.MapEntity(_entityManager.GetEntity(entity)).ToArray();
        if (images.Length == 0 && !string.IsNullOrEmpty(entry.Prototype)) images = TguiSpriteImages.Shared.Item(entry.Prototype).ToArray();
        return new TguiData().String("id", entity.ToString()).String("name", entry.Name ?? button.Text)
            .String("type", _weaponTypes.GetValueOrDefault(entity).ToString().ToLowerInvariant())
            .String("key", key).String("keyLabel", key.StartsWith("Num", StringComparison.Ordinal) && key.Length == 4 ? key.Substring(3) : key)
            .Array("images", images)
            .Bool("selected", button.Pressed).Bool("disabled", button.Disabled)
            .Number("reload", (float)progress).Number("reloadSeconds", (float)remaining);
    }

    public TguiData TguiState() => new TguiData().String("status", ServerStatus.Text)
        .Bool("hasWeapons", _currentState is { Connected: true, FireControllables.Length: > 0 })
        .Bool("available", _currentState != null).Array("entries", WeaponsList.Select(pair => WeaponState(pair.Key, pair.Value)));

    public void TguiAction(TguiActionData args)
    {
        if (args.String("scope") is { } scope)
        {
            var target = WeaponsList.Keys.FirstOrDefault(id => id.ToString() == args.String("id"));
            if (!WeaponsList.ContainsKey(target)) return;
            ToggleWeaponSelection(target, scope is "all" or "category", scope == "all");
            return;
        }
        switch (args.String("id"))
        {
            case "refresh": OnServerRefresh?.Invoke(); return;
            case "all": SelectAllWeapons(null!); return;
            case "none": UnselectAllWeapons(null!); return;
            case "ballistic": SelectBallisticWeapons(null!); return;
            case "energy": SelectEnergyWeapons(null!); return;
            case "missile": SelectMissileWeapons(null!); return;
        }
        foreach (var (entity, button) in WeaponsList)
        {
            if (entity.ToString() != args.String("id") || button.Disabled) continue;
            button.Pressed ^= true;
            OnWeaponSelectionChanged?.Invoke();
            UpdateAllWeaponButtonTexts();
            break;
        }
    }
}
