using System.Linq;
using System.Numerics;
using Content.Server.Gatherable;
using Content.Server.Mech.Systems;
using Content.Server.Popups;
using Content.Shared.Actions;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Mining.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Equipment.EntitySystems;

[RegisterComponent]
public sealed partial class MechClarkeDrillControlComponent : Component
{
    public EntityUid? DeepAction;
    public EntityUid? WideAction;
    public TimeSpan ReadyAt;
}

[RegisterComponent]
public sealed partial class MechClarkeDrillBitComponent : Component
{
    [DataField] public int Depth = 2;
    [DataField] public int HalfWidth = 1;
    [DataField] public FixedPoint2 EnergyPerTile = 24;
    [DataField] public float Recovery = 2f;
}

public sealed class MechClarkeDrillSystem : EntitySystem
{
    private static readonly EntProtoId DeepAction = "ActionMechClarkeDrillDeep";
    private static readonly EntProtoId WideAction = "ActionMechClarkeDrillWide";
    private const float Reach = 1.8f;

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private GatherableSystem _gatherable = default!;
    [Dependency] private MechSystem _mech = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<MechClarkeDrillControlComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<MechClarkeDrillControlComponent, MechClarkeDrillEvent>(OnDrill);
    }

    private void OnPilotInserted(EntityUid uid, MechClarkeDrillControlComponent control, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref control.DeepAction, DeepAction, uid);
        _actions.AddAction(args.Entity, ref control.WideAction, WideAction, uid);
    }

    private void OnDrill(EntityUid uid, MechClarkeDrillControlComponent control, MechClarkeDrillEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer ||
            !TryComp<MechPilotComponent>(args.Performer, out var pilot) || pilot.Mech != uid ||
            control.ReadyAt > _timing.CurTime)
            return;

        if (mech.CurrentSelectedEquipment is not { } tool ||
            !mech.EquipmentContainer.Contains(tool) ||
            !TryComp<MechEquipmentComponent>(tool, out var equipment) || equipment.EquipmentOwner != uid ||
            !TryComp<MechClarkeDrillBitComponent>(tool, out var drill))
        {
            _popup.PopupEntity(Loc.GetString("clarke-drill-select"), uid, args.Performer);
            return;
        }

        if (!TryComp<TransformComponent>(args.Target, out var target) || !target.Anchored ||
            target.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var gridComp) ||
            !CanMine(args.Target, tool) || !_interaction.InRangeUnobstructed(uid, args.Target, range: Reach))
            return;

        var origin = _transform.ToCoordinates(grid, _transform.GetMapCoordinates(uid));
        var first = _maps.CoordinatesToTile(grid, gridComp, target.Coordinates);
        var offset = _maps.TileCenterToVector((grid, gridComp), first) - origin.Position;
        var forward = FacingTile(offset);
        var rocks = new List<EntityUid>(5) { args.Target };
        if (args.Wide)
        {
            var side = new Vector2i(-forward.Y, forward.X);
            CollectStrip(grid, gridComp, first, side, Math.Clamp(drill.HalfWidth, 0, 2), tool, rocks);
            CollectStrip(grid, gridComp, first, new Vector2i(-side.X, -side.Y), Math.Clamp(drill.HalfWidth, 0, 2), tool, rocks);
        }
        else
        {
            CollectStrip(grid, gridComp, first, forward, Math.Clamp(drill.Depth, 1, 3) - 1, tool, rocks);
        }

        if (!_mech.TryChangeEnergy(uid, -(drill.EnergyPerTile * rocks.Count), mech))
        {
            _popup.PopupEntity(Loc.GetString("clarke-drill-no-charge"), uid, args.Performer);
            return;
        }

        args.Handled = true;
        var now = _timing.CurTime;
        var recovery = TimeSpan.FromSeconds(drill.Recovery);
        control.ReadyAt = now + recovery;
        _actions.SetCooldown(control.DeepAction, now, control.ReadyAt);
        _actions.SetCooldown(control.WideAction, now, control.ReadyAt);
        foreach (var rock in rocks)
        {
            if (CanMine(rock, tool))
                _gatherable.Gather(rock, uid);
        }
    }

    private static Vector2i FacingTile(Vector2 delta)
    {
        return MathF.Abs(delta.X) >= MathF.Abs(delta.Y)
            ? new Vector2i(delta.X >= 0 ? 1 : -1, 0)
            : new Vector2i(0, delta.Y >= 0 ? 1 : -1);
    }

    private bool CanMine(EntityUid rock, EntityUid drill)
    {
        return HasComp<MiningScannerViewableComponent>(rock) && _gatherable.CanGatherWith(rock, drill);
    }

    private void CollectStrip(EntityUid grid, MapGridComponent gridComp, Vector2i start, Vector2i step,
        int limit, EntityUid tool, List<EntityUid> rocks)
    {
        var tile = start;
        for (var i = 0; i < limit; i++)
        {
            tile += step;
            EntityUid? rock = null;
            foreach (var entity in _maps.GetAnchoredEntities(grid, gridComp, tile))
            {
                if (CanMine(entity, tool))
                {
                    rock ??= entity;
                    continue;
                }

                // An empty or blocked tile ends this strip; never drill through a structure.
                if (TryComp<PhysicsComponent>(entity, out var physics) && physics.CanCollide &&
                    TryComp<FixturesComponent>(entity, out var fixtures) && fixtures.Fixtures.Values.Any(fixture => fixture.Hard))
                    return;
            }

            if (rock is not { } next || rocks.Contains(next))
                return;
            rocks.Add(next);
        }
    }
}
