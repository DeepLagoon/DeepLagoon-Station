using Content.Server.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.Timing;

namespace Content.Server.Chemistry.EntitySystems;

public sealed partial class SolutionPurgeSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutionContainer = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SolutionPurgeComponent, ComponentInit>(OnInit);
    }

    private void OnInit(Entity<SolutionPurgeComponent> ent, ref ComponentInit args)
    {
        CachePreserve(ent.Comp);
    }

    private static string[] CachePreserve(SolutionPurgeComponent component)
    {
        if (component.PreservedReagentIds != null)
            return component.PreservedReagentIds;

        if (component.Preserve.Count == 0)
        {
            component.PreservedReagentIds = Array.Empty<string>();
            return component.PreservedReagentIds;
        }

        var ids = new string[component.Preserve.Count];
        for (var i = 0; i < component.Preserve.Count; i++)
        {
            ids[i] = component.Preserve[i].Id;
        }

        component.PreservedReagentIds = ids;
        return ids;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<SolutionPurgeComponent, SolutionContainerManagerComponent>();
        while (query.MoveNext(out var uid, out var purge, out var manager))
        {
            if (_timing.CurTime < purge.NextPurgeTime)
                continue;

            // timer ignores if it's empty, it's just a fixed cycle
            purge.NextPurgeTime += purge.Duration;
            if (_solutionContainer.TryGetSolution((uid, manager), purge.Solution, out var solution))
                _solutionContainer.SplitSolutionWithout(solution.Value, purge.Quantity, CachePreserve(purge));
        }
    }
}
