using System.Linq;
using Robust.Shared.Configuration;
using Robust.Shared.Physics;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Performance;

[CVarDefs]
public sealed class PhysicsWakeAuditCVars
{
    public static readonly CVarDef<bool> Enabled = CVarDef.Create("physics.wake_audit", false, CVar.SERVERONLY);
}

/// <summary>Bounded, opt-in observation of wake/sleep churn; never changes a body's state.</summary>
public sealed class PhysicsWakeAuditSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _clock = default!;
    private const int TrackedLimit = 4096;
    private readonly Dictionary<EntityUid, GameTick> _slept = new();
    private readonly Queue<(EntityUid Entity, GameTick Tick)> _sleepOrder = new();
    private readonly Dictionary<string, Counts> _counts = new();
    private bool _enabled;
    private TimeSpan _nextReport;
    private sealed class Counts { public int Wakes, Sleeps, RapidWakes, WakesAtRest; }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PhysicsWakeEvent>(OnWake);
        SubscribeLocalEvent<PhysicsSleepEvent>(OnSleep);
        _config.OnValueChanged(PhysicsWakeAuditCVars.Enabled, SetEnabled, true);
    }

    private void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        _counts.Clear(); _slept.Clear(); _sleepOrder.Clear();
        _nextReport = _clock.RealTime + TimeSpan.FromSeconds(30);
    }

    private Counts GetCounts(EntityUid uid)
    {
        var id = TryComp<MetaDataComponent>(uid, out var metadata) ? metadata.EntityPrototype?.ID ?? "<none>" : "<deleted>";
        if (!_counts.ContainsKey(id) && _counts.Count >= 256) id = "<other>";
        if (!_counts.TryGetValue(id, out var counts)) _counts.Add(id, counts = new Counts());
        return counts;
    }

    private void OnSleep(ref PhysicsSleepEvent args)
    {
        if (!_enabled) return;
        GetCounts(args.Entity).Sleeps++;
        while (_sleepOrder.Count >= TrackedLimit)
        {
            var old = _sleepOrder.Dequeue();
            if (_slept.TryGetValue(old.Entity, out var tick) && tick == old.Tick) _slept.Remove(old.Entity);
        }
        _slept[args.Entity] = _clock.CurTick;
        _sleepOrder.Enqueue((args.Entity, _clock.CurTick));
    }

    private void OnWake(ref PhysicsWakeEvent args)
    {
        if (!_enabled) return;
        var counts = GetCounts(args.Entity);
        counts.Wakes++;
        if (_slept.Remove(args.Entity, out var slept) && _clock.CurTick.Value - slept.Value <= 60)
            counts.RapidWakes++;
        // Wake is raised before a new force/velocity may be applied. This is a signal
        // for investigation, not proof that the wake is unnecessary.
        if (args.Body.LinearVelocity.LengthSquared() < 1e-8f && MathF.Abs(args.Body.AngularVelocity) < 1e-5f)
            counts.WakesAtRest++;
    }

    public override void Update(float frameTime)
    {
        if (!_enabled || _clock.RealTime < _nextReport) return;
        _nextReport = _clock.RealTime + TimeSpan.FromSeconds(30);
        foreach (var (prototype, c) in _counts.OrderByDescending(c => c.Value.RapidWakes).ThenByDescending(c => c.Value.Wakes).Take(8))
            Log.Info($"Physics wake audit: prototype={prototype} wakes={c.Wakes} sleeps={c.Sleeps} rapid_wakes={c.RapidWakes} wakes_at_rest={c.WakesAtRest}");
        _counts.Clear();
    }

    public override void Shutdown()
    {
        _config.UnsubValueChanged(PhysicsWakeAuditCVars.Enabled, SetEnabled);
        SetEnabled(false);
        base.Shutdown();
    }
}
