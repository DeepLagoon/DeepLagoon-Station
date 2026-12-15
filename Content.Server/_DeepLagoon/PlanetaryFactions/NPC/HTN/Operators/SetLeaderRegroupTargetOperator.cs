using System.Threading;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.Server._DeepLagoon.PlanetaryFactions.NPC.HTN.Operators;

public sealed partial class SetLeaderRegroupTargetOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entManager = default!;
    private SharedTransformSystem _transform = default!;

    [DataField] public string TargetKey = "MovementTarget";
    [DataField] public bool RemoveKeyOnFinish = true;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        if (!TryGetRegroup(blackboard, out var coords))
            return (false, null);
        return (true, new Dictionary<string, object> { { TargetKey, coords } });
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        if (TryGetRegroup(blackboard, out var coords))
            blackboard.SetValue(TargetKey, coords);
    }

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        if (RemoveKeyOnFinish)
            blackboard.Remove<EntityCoordinates>(TargetKey);
    }

    private bool TryGetRegroup(NPCBlackboard blackboard, out EntityCoordinates coords)
    {
        coords = default;
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<SquadBotComponent>(owner, out var bot) || bot.Leader == null)
            return false;
        if (!_entManager.TryGetComponent<TransformComponent>(owner, out var xform) ||
            !_entManager.TryGetComponent<TransformComponent>(bot.Leader.Value, out var leaderXform))
            return false;
        if (xform.MapID != leaderXform.MapID)
            return false;
        var leaderPos = _transform.GetWorldPosition(leaderXform);
        coords = new EntityCoordinates(leaderXform.ParentUid, leaderPos.X, leaderPos.Y);
        return true;
    }
}
