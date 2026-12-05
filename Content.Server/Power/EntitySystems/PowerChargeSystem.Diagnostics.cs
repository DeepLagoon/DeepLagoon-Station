using System.Diagnostics;
using Robust.Shared.Configuration;

namespace Content.Server.Power.EntitySystems;

public sealed partial class PowerChargeSystem
{
    [Dependency] private IConfigurationManager _configuration = default!;

    public PowerChargeDiagnostics? LastDiagnostics { get; private set; }
}

public enum PowerChargePhase : byte { Calculation, Appearance, UserInterface, Transition }

public readonly record struct PowerChargeSample(double CalculationMs, double AppearanceMs,
    double UserInterfaceMs, double TransitionMs)
{
    public double TotalMs => CalculationMs + AppearanceMs + UserInterfaceMs + TransitionMs;
    public PowerChargePhase SlowestPhase => TransitionMs >= Math.Max(CalculationMs, Math.Max(AppearanceMs, UserInterfaceMs))
        ? PowerChargePhase.Transition : UserInterfaceMs >= Math.Max(CalculationMs, AppearanceMs)
            ? PowerChargePhase.UserInterface : AppearanceMs >= CalculationMs ? PowerChargePhase.Appearance : PowerChargePhase.Calculation;
}

public sealed class PowerChargeDiagnostics
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly TimeSpan _pause = GC.GetTotalPauseDuration();
    private double _deviceMs;
    public int Devices { get; private set; }
    public EntityUid SlowestEntity { get; private set; }
    public PowerChargeSample Slowest { get; private set; }
    public PowerChargeSample Totals { get; private set; }
    public double TotalMs { get; private set; }
    public double GcPauseMs { get; private set; }
    public double UnattributedMs => Math.Max(0, TotalMs - _deviceMs);

    public void Complete()
    {
        TotalMs = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        GcPauseMs = (GC.GetTotalPauseDuration() - _pause).TotalMilliseconds;
    }

    public void Add(EntityUid uid, PowerChargeSample sample)
    {
        Devices++;
        _deviceMs += sample.TotalMs;
        Totals = new(Totals.CalculationMs + sample.CalculationMs, Totals.AppearanceMs + sample.AppearanceMs,
            Totals.UserInterfaceMs + sample.UserInterfaceMs, Totals.TransitionMs + sample.TransitionMs);
        if (Devices == 1 || sample.TotalMs > Slowest.TotalMs)
        {
            SlowestEntity = uid;
            Slowest = sample;
        }
    }
}

/// <summary>Stack-only stage clock; no clock reads when performance diagnostics are disabled.</summary>
public struct PowerChargeTrace
{
    private readonly bool _enabled;
    private long _last, _calculation, _appearance, _ui, _transition;
    private PowerChargePhase _phase;

    public PowerChargeTrace(bool enabled)
    {
        _enabled = enabled;
        _last = enabled ? Stopwatch.GetTimestamp() : 0;
    }

    public void Next(PowerChargePhase phase)
    {
        if (!_enabled) return;
        Mark(Stopwatch.GetTimestamp());
        _phase = phase;
    }

    private void Mark(long now)
    {
        var elapsed = now - _last;
        switch (_phase)
        {
            case PowerChargePhase.Calculation: _calculation += elapsed; break;
            case PowerChargePhase.Appearance: _appearance += elapsed; break;
            case PowerChargePhase.UserInterface: _ui += elapsed; break;
            case PowerChargePhase.Transition: _transition += elapsed; break;
        }
        _last = now;
    }

    public PowerChargeSample Finish()
    {
        if (!_enabled) return default;
        Mark(Stopwatch.GetTimestamp());
        var milliseconds = 1000.0 / Stopwatch.Frequency;
        return new(_calculation * milliseconds, _appearance * milliseconds,
            _ui * milliseconds, _transition * milliseconds);
    }
}
