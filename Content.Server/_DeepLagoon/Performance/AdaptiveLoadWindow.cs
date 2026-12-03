namespace Content.Server._DeepLagoon.Performance;

/// <summary>Weighted wall-clock observation; a single short GC pause must not indefinitely prevent recovery.</summary>
public sealed class AdaptiveLoadWindow(double minimumSeconds = 5)
{
    private readonly Queue<(double Seconds, uint Ticks, double WorkMs, int WorkTicks)> _samples = new();
    private double _seconds, _workMs;
    private long _ticks, _workTicks;
    public double Tps => _seconds > 0 ? _ticks / _seconds : 0;
    public double WorkMs => _workTicks > 0 ? _workMs / _workTicks : 0;

    public void Add(double seconds, uint ticks, double workMs, int workTicks)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || !double.IsFinite(workMs) || workMs < 0 || workTicks <= 0) return;
        _samples.Enqueue((seconds, ticks, workMs, workTicks));
        _seconds += seconds; _ticks += ticks; _workMs += workMs; _workTicks += workTicks;
        while (_samples.TryPeek(out var oldest) && _seconds - oldest.Seconds >= minimumSeconds)
        {
            _samples.Dequeue(); _seconds -= oldest.Seconds; _ticks -= oldest.Ticks;
            _workMs -= oldest.WorkMs; _workTicks -= oldest.WorkTicks;
        }
    }

    public void Clear()
    {
        _samples.Clear(); _seconds = _workMs = 0; _ticks = _workTicks = 0;
    }
}
