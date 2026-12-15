using System.Threading;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Map;

namespace Content.Server._DeepLagoon.PlanetaryFactions.NPC.HTN.Operators;

public sealed partial class SetSquadMoveTargetOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entManager = default!;

    [DataField] public string TargetKey = "MovementTarget";
    [DataField] public bool RemoveKeyOnFinish = true;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<SquadMoveOrderComponent>(owner, out var move) || move.TargetTile == null)
            return (false, null);
        if (!_entManager.TryGetComponent<TransformComponent>(owner, out var xform))
            return (false, null);
        var coords = new EntityCoordinates(xform.ParentUid, move.TargetTile.Value.X + 0.5f, move.TargetTile.Value.Y + 0.5f);
        return (true, new Dictionary<string, object> { { TargetKey, coords } });
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<SquadMoveOrderComponent>(owner, out var move) || move.TargetTile == null)
            return;
        if (!_entManager.TryGetComponent<TransformComponent>(owner, out var xform))
            return;
        blackboard.SetValue(TargetKey, new EntityCoordinates(xform.ParentUid, move.TargetTile.Value.X + 0.5f, move.TargetTile.Value.Y + 0.5f));
    }

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        if (RemoveKeyOnFinish)
            blackboard.Remove<EntityCoordinates>(TargetKey);
    }
}
