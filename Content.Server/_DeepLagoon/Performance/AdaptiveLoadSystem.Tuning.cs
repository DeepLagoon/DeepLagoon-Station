using System.Globalization;
using System.Linq;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class AdaptiveLoadSystem
{
    private interface ISetting : IDisposable
    {
        void Capture();
        void Apply(AdaptiveLoadProfile profile);
        void Restore();
        string Describe();
    }

    private sealed class Setting<T> : ISetting where T : notnull
    {
        private readonly AdaptiveLoadSystem _owner;
        private readonly CVarDef<T> _cvar;
        private readonly Func<T, AdaptiveLoadProfile, T> _scale;
        private readonly Action<T> _changed;
        private T _baseline;
        public Setting(AdaptiveLoadSystem owner, CVarDef<T> cvar, Func<T, AdaptiveLoadProfile, T> scale)
        {
            _owner = owner; _cvar = cvar; _scale = scale; _baseline = owner._config.GetCVar(cvar);
            _changed = value =>
            {
                if (owner._applying) return;
                _baseline = value;
                if (owner._enabled) owner._settingsDirty = true;
            };
            owner._config.OnValueChanged(cvar, _changed);
        }
        public void Capture() => _baseline = _owner._config.GetCVar(_cvar);
        public void Apply(AdaptiveLoadProfile profile)
        {
            var value = _scale(_baseline, profile);
            if (!EqualityComparer<T>.Default.Equals(value, _owner._config.GetCVar(_cvar))) _owner._config.SetCVar(_cvar, value);
        }
        public void Restore()
        {
            if (!EqualityComparer<T>.Default.Equals(_baseline, _owner._config.GetCVar(_cvar)))
                _owner._config.SetCVar(_cvar, _baseline);
        }
        public string Describe() => _cvar.Name + "=" + Convert.ToString(_owner._config.GetCVar(_cvar), CultureInfo.InvariantCulture);
        public void Dispose() => _owner._config.UnsubValueChanged(_cvar, _changed);
    }

    private readonly List<ISetting> _settings = new();
    public string Actions => _enabled ? string.Join("; ", _settings.Select(s => s.Describe())) : "";
    private void Own<T>(CVarDef<T> cvar, Func<T, AdaptiveLoadProfile, T> scale) where T : notnull
        => _settings.Add(new Setting<T>(this, cvar, scale));

    private void InitializeTuning()
    {
        Own(Robust.Shared.CVars.NetTickrate, (int value, AdaptiveLoadProfile _) => 30);
        Own(Robust.Shared.CVars.VelocityIterations, (int value, AdaptiveLoadProfile p) => !p.Physics ? value :
            LowerInt(value, p.Level switch { 1 => .75, 2 => .5, 3 => .375, 4 => .25, _ => .125 }, 1));
        Own(Robust.Shared.CVars.PositionIterations, (int value, AdaptiveLoadProfile p) => !p.Physics ? value :
            Math.Min(value, p.Level <= 2 ? 2 : 1));
        Own(Robust.Shared.CVars.TargetMinimumTickrate, (int value, AdaptiveLoadProfile p) =>
            p.Physics && p.Level >= 2 ? Math.Min(value, 30) : value);
        Own(Robust.Shared.CVars.TimeToSleep, (float value, AdaptiveLoadProfile p) =>
            p.Physics ? Math.Min(value, Math.Max(.05f, value * (float)p.BackgroundFactor)) : value);
        Own(Robust.Shared.CVars.MaxLinVelocity, (float value, AdaptiveLoadProfile p) =>
            p.Physics && p.Level == 5 ? Math.Min(value, 120f) : value);
        Own(Robust.Shared.CVars.NetPvsCompressLevel, (int value, AdaptiveLoadProfile p) => p.Pvs ? Math.Min(value, 1) : value);
        Own(Robust.Server.GameStates.PvsUpdateCVars.Limit, (int value, AdaptiveLoadProfile p) =>
            !p.Pvs || p.Level < 2 ? value : value > 0 ? Math.Min(value, p.Level < 4 ? 512 : 256) : p.Level < 4 ? 512 : 256);
        Own(Robust.Shared.CVars.NetMaxUpdateRange, (float value, AdaptiveLoadProfile p) => PvsRange(value, p));
        Own(Robust.Shared.CVars.NetPvsPriorityRange, (float value, AdaptiveLoadProfile p) => PvsRange(value, p));
        Own(CCVars.NPCMaxUpdates, (int value, AdaptiveLoadProfile p) => p.Npc ? LowerInt(value, p.BackgroundFactor, 16) : value);
        Own(CCVars.AtmosMaxProcessTime, (float value, AdaptiveLoadProfile p) =>
            p.Atmosphere ? Math.Min(value, Math.Max(.25f, value * (float)p.BackgroundFactor)) : value);
        Own(CCVars.AtmosTickRate, (float value, AdaptiveLoadProfile p) =>
            p.Atmosphere ? Math.Min(value, Math.Max(2, value * (float)p.BackgroundFactor)) : value);
    }

    private float PvsRange(float baseline, AdaptiveLoadProfile profile)
    {
        if (!profile.Pvs || profile.Level < 4) return baseline;
        var minimum = (float)SafeSeconds(_config.GetCVar(AdaptiveLoadCVars.MinimumPvsRange), 18, 8, 64);
        return Math.Min(baseline, Math.Max(minimum, baseline * (profile.Level == 4 ? .9f : .75f)));
    }

    private static int LowerInt(int value, double factor, int minimum)
        => Math.Min(value, Math.Max(minimum, (int)Math.Ceiling(value * factor)));

    private void ApplyTuning()
    {
        _applying = true;
        try
        {
            foreach (var setting in _settings) setting.Apply(_profile);
            SetPhysicsDormancy(FreezeInactive);
            RaiseNetworkEvent(PhysicsSettings());
        }
        finally { _applying = false; }
    }

    private void RestoreTuning()
    {
        _applying = true;
        try
        {
            SetPhysicsDormancy(false);
            foreach (var setting in _settings) setting.Restore();
            RaiseNetworkEvent(PhysicsSettings());
        }
        finally { _applying = false; }
    }
}
