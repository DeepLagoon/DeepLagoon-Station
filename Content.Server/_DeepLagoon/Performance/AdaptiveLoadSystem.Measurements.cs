using System.Diagnostics;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class AdaptiveLoadSystem
{
    private long _atmosWork, _npcWork;
    public readonly struct WorkTimer : IDisposable
    {
        private readonly AdaptiveLoadSystem? _owner;
        private readonly bool _atmos;
        private readonly long _start;
        internal WorkTimer(AdaptiveLoadSystem owner, bool atmos)
        { _owner = owner; _atmos = atmos; _start = Stopwatch.GetTimestamp(); }
        public void Dispose()
        {
            if (_owner == null) return;
            var elapsed = Stopwatch.GetTimestamp() - _start;
            if (_atmos) _owner._atmosWork += elapsed;
            else _owner._npcWork += elapsed;
        }
    }
    public WorkTimer MeasureAtmosphere() => _enabled ? new(this, true) : default;
    public WorkTimer MeasureNpc() => _enabled ? new(this, false) : default;
    private double WorkMilliseconds(long ticks) => _workTicks > 0 ? ticks * 1000d / Stopwatch.Frequency / _workTicks : 0;
}
