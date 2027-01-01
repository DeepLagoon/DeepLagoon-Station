using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.Containers;

namespace Content.Server.Botany.Systems;

[RegisterComponent]
public sealed partial class GrinderCryostasisComponent : Component { }

public sealed partial class BumanSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GrinderCryostasisComponent, EntInsertedIntoContainerMessage>(OnInsert);
        SubscribeLocalEvent<GrinderCryostasisComponent, EntRemovedFromContainerMessage>(OnRemove);
    }

    private void OnInsert(Entity<GrinderCryostasisComponent> machine, ref EntInsertedIntoContainerMessage ev)
    {
        if (ev.Container.ID == "dlCryostasis")
            SetReactions(machine, false);
    }

    private void OnRemove(Entity<GrinderCryostasisComponent> machine, ref EntRemovedFromContainerMessage ev)
    {
        if (ev.Container.ID == "dlCryostasis")
            SetReactions(machine, true);
    }

    private void SetReactions(EntityUid machine, bool enabled)
    {
        if (!_solutions.TryGetSolution(machine, "output", out var target, out var solution))
            return;

        solution.CanReact = enabled;
        _solutions.UpdateChemicals(target.Value);
    }
}
