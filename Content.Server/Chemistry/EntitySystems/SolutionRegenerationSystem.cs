using Content.Server.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.FixedPoint;
using Robust.Shared.Timing;

namespace Content.Server.Chemistry.EntitySystems;

public sealed partial class SolutionRegenerationSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutionContainer = default!;
    [Dependency] private IGameTiming _timing = default!;

    // A lower bound only. Removal and automatic unpause can make it early,
    // never late. New timers invalidate it, even inside a solution callback.
    private TimeSpan _earliest = TimeSpan.MinValue;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SolutionRegenerationComponent, ComponentStartup>((_, _, _) =>
            _earliest = TimeSpan.MinValue);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Most timers are idle. Only look up pause state and the solution manager
        // when a timer is due. Neither a pause nor a missing manager consumes a cycle.
        var now = _timing.CurTime;
        if (now < _earliest)
            return;

        _earliest = TimeSpan.MaxValue;
        var metadata = GetEntityQuery<MetaDataComponent>();
        var managers = GetEntityQuery<SolutionContainerManagerComponent>();
        var query = AllEntityQuery<SolutionRegenerationComponent>();
        while (query.MoveNext(out var uid, out var regen))
        {
            if (now < regen.NextRegenTime ||
                !metadata.TryGetComponent(uid, out var meta) || meta.EntityPaused ||
                !managers.TryGetComponent(uid, out var manager))
            {
                if (regen.NextRegenTime < _earliest)
                    _earliest = regen.NextRegenTime;
                continue;
            }

            // timer ignores if its full, it's just a fixed cycle
            regen.NextRegenTime = now + regen.Duration;
            if (regen.NextRegenTime < _earliest)
                _earliest = regen.NextRegenTime;
            if (_solutionContainer.ResolveSolution((uid, manager), regen.SolutionName, ref regen.SolutionRef, out var solution))
            {
                var amount = FixedPoint2.Min(solution.AvailableVolume, regen.Generated.Volume);
                if (amount <= FixedPoint2.Zero)
                    continue;

                // dont bother cloning and splitting if adding the whole thing
                Solution generated;
                if (amount == regen.Generated.Volume)
                {
                    generated = regen.Generated;
                }
                else
                {
                    generated = regen.Generated.Clone().SplitSolution(amount);
                }

                _solutionContainer.TryAddSolution(regen.SolutionRef.Value, generated);
            }
        }
    }
}
