using System.Numerics;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Robust.Shared.Maths;

namespace Content.Server._DeepLagoon.PlanetaryFactions.NPC.HTN.Preconditions;

public sealed partial class SquadMustRegroupPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entManager = default!;
    private SharedTransformSystem _transform = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<SquadBotComponent>(owner, out var bot) || bot.Leader == null)
            return false;
        if (!_entManager.TryGetComponent<TransformComponent>(owner, out var xform) ||
            !_entManager.TryGetComponent<TransformComponent>(bot.Leader.Value, out var leaderXform))
            return false;
        if (xform.MapID != leaderXform.MapID)
            return true;
        var ownerPos = _transform.GetWorldPosition(xform);
        var leaderPos = _transform.GetWorldPosition(leaderXform);
        var max = bot.MaxLooseDistance;
        return (ownerPos - leaderPos).LengthSquared() > max * max;
    }
}
