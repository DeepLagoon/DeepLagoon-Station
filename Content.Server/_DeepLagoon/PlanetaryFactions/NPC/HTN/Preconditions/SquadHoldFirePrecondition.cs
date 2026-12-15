using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;

namespace Content.Server._DeepLagoon.PlanetaryFactions.NPC.HTN.Preconditions;

public sealed partial class SquadHoldFirePrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entManager = default!;

    [DataField] public bool ShouldHoldFire = true;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<SquadBotComponent>(owner, out var bot))
            return false;
        return bot.HoldFire == ShouldHoldFire;
    }
}
