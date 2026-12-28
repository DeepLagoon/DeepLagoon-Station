using Robust.Shared.Timing;
using Robust.Shared.Configuration;
using Content.Shared.CCVar;
using Content.Shared.Psionics.Glimmer;

namespace Content.Server.Psionics.Glimmer;

/// <summary>
/// Handles the passive reduction of glimmer.
/// </summary>
public sealed partial class PassiveGlimmerReductionSystem : EntitySystem
{
    [Dependency] private GlimmerSystem _glimmerSystem = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    internal readonly GlimmerHistory History = new();
    public TimeSpan NextUpdateTime = default!;
    public TimeSpan LastUpdateTime = default!;

    private TimeSpan _targetUpdatePeriod;
    private float _glimmerLinearDecay;
    private bool _enabled;

    public override void Initialize()
    {
        base.Initialize();
        _enabled = _cfg.GetCVar(CCVars.GlimmerEnabled);
        _cfg.OnValueChanged(CCVars.GlimmerLinearDecayPerSecond, UpdatePassiveGlimmer, true);
        _cfg.OnValueChanged(CCVars.GlimmerEnabled, value => _enabled = value, true);
        _cfg.OnValueChanged(CCVars.GlimmerDecayUpdateInterval, value => _targetUpdatePeriod = TimeSpan.FromSeconds(value), true);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (!_enabled)
            return;

        var glimmerDecay = _glimmerLinearDecay * frameTime;

        _glimmerSystem.DeltaGlimmerOutput(-glimmerDecay);
        History.Add((int) Math.Round(_glimmerSystem.GlimmerOutput));
    }

    private void UpdatePassiveGlimmer(float value) => _glimmerLinearDecay = value;
}

// The monitor displays the last 15 buckets of 1, 10, 50 or 100 samples.
// Discard complete 100-sample blocks only, preserving every interval's
// original boundaries, including the last partially filled bucket.
internal sealed class GlimmerHistory
{
    private const int Block = 100;
    private const int Capacity = 15 * Block;
    private readonly List<int> _values = new(Capacity);

    public int Count => _values.Count;

    public void Add(int value)
    {
        if (_values.Count == Capacity)
            _values.RemoveRange(0, Block);
        _values.Add(value);
    }

    public List<int> Snapshot() => new(_values);
}
