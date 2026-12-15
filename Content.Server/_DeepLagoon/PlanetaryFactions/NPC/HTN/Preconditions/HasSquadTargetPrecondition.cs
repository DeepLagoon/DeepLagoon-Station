using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;

namespace Content.Server._DeepLagoon.PlanetaryFactions.NPC.HTN.Preconditions;

public sealed partial class HasSquadTargetPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<SquadBotComponent>(owner, out var bot))
            return false;
        return bot.AssignedTarget != null && _entManager.EntityExists(bot.AssignedTarget.Value);
    }
}
