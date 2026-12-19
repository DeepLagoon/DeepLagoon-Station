using System.Linq;
using System.Numerics;
using Content.Server.Gatherable;
using Content.Server.Mech.Systems;
using Content.Server.Popups;
using Content.Shared.Actions;
using Content.Shared.FixedPoint;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Mining.Components;
using Content.Shared.Physics;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Equipment.EntitySystems;

[RegisterComponent]
public sealed partial class MechClarkeDrillControlComponent : Component
{
    public EntityUid? ToggleAction;
    public bool Extended;
    public TimeSpan ReadyAt;
}

[RegisterComponent]
public sealed partial class MechClarkeDrillBitComponent : Component
{
    [DataField] public int Depth = 3;
    [DataField] public FixedPoint2 EnergyPerTile = 24;
    [DataField] public float Recovery = 0.8f;
}

public sealed class MechClarkeDrillSystem : EntitySystem
{
    private static readonly EntProtoId ToggleAction = "ActionMechClarkeDrillDeep";
    private const int SwingMask = (int) (CollisionGroup.MobMask | CollisionGroup.Opaque);

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private GatherableSystem _gatherable = default!;
    [Dependency] private MechSystem _mech = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<MechClarkeDrillControlComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<MechClarkeDrillControlComponent, EntRemovedFromContainerMessage>(OnPilotRemoved);
        SubscribeLocalEvent<MechClarkeDrillControlComponent, MechClarkeDrillEvent>(OnToggle);
        SubscribeLocalEvent<MechClarkeDrillBitComponent, MeleeHitEvent>(OnDrillHit);
    }

    private void OnPilotInserted(EntityUid uid, MechClarkeDrillControlComponent control, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref control.ToggleAction, ToggleAction, uid);
        SetMode(control, false);
    }

    private void OnPilotRemoved(EntityUid uid, MechClarkeDrillControlComponent control, EntRemovedFromContainerMessage args)
    {
        if (TryComp<MechComponent>(uid, out var mech) && args.Container == mech.PilotSlot)
            SetMode(control, false);
    }

    private void SetMode(MechClarkeDrillControlComponent control, bool enabled)
    {
        control.Extended = enabled;
        _actions.SetToggled(control.ToggleAction, enabled);
    }

    private void OnToggle(EntityUid uid, MechClarkeDrillControlComponent control, MechClarkeDrillEvent args)
    {
        if (args.Handled || !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != args.Performer ||
            !TryComp<MechPilotComponent>(args.Performer, out var pilot) || pilot.Mech != uid)
            return;

        args.Handled = true;
        if (!control.Extended &&
            (mech.CurrentSelectedEquipment is not { } selected || !mech.EquipmentContainer.Contains(selected) ||
             !HasComp<MechClarkeDrillBitComponent>(selected)))
        {
            _popup.PopupEntity(Loc.GetString("clarke-drill-select"), uid, args.Performer);
            return;
        }

        SetMode(control, !control.Extended);
        _popup.PopupEntity(Loc.GetString(control.Extended ? "clarke-drill-extended-on" : "clarke-drill-extended-off"),
            uid, args.Performer);
    }

    private void OnDrillHit(EntityUid tool, MechClarkeDrillBitComponent drill, MeleeHitEvent args)
    {
        if (args.Handled || !args.IsHit || args.Weapon != tool ||
            !TryComp<MechEquipmentComponent>(tool, out var equipment) || equipment.EquipmentOwner is not { } uid ||
            !TryComp<MechClarkeDrillControlComponent>(uid, out var control) || !control.Extended ||
            !TryComp<MechComponent>(uid, out var mech) || mech.Broken ||
            mech.CurrentSelectedEquipment != tool || !mech.EquipmentContainer.Contains(tool) ||
            mech.PilotSlot.ContainedEntity is not { } pilot || (args.User != uid && args.User != pilot) ||
            !TryComp<MechPilotComponent>(pilot, out var rider) || rider.Mech != uid)
            return;

        var wide = args.Direction.HasValue;
        var aim = args.Direction.GetValueOrDefault();
        var aimLength = aim.LengthSquared();
        if (wide && (!float.IsFinite(aimLength) || aimLength < 0.0001f))
            return;

        if (!TryComp<MeleeWeaponComponent>(tool, out var melee))
            return;

        // A wide swing is centered on the first rock under the server-side aim,
        // even when the client did not predict that rock as a hit.
        var direction = wide ? Vector2.Normalize(aim) : Vector2.Zero;
        var limit = wide ? MathF.Min(melee.Range, MathF.Sqrt(aimLength)) : melee.Range;
        EntityUid firstRock;
        EntityUid grid;
        TransformComponent target;
        if ((!wide || !TryGetAimedRock(uid, tool, direction, limit, out firstRock, out grid, out target)) &&
            !TryGetImpact(uid, tool, args.HitEntities, direction, out firstRock, out grid, out target))
            return;

        if (!TryComp<MapGridComponent>(grid, out var gridComp))
            return;

        var origin = _transform.ToCoordinates(grid, _transform.GetMapCoordinates(uid));
        var first = _maps.CoordinatesToTile(grid, gridComp, target.Coordinates);
        var offset = _maps.TileCenterToVector((grid, gridComp), first) - origin.Position;
        if (wide && Matrix3x2.Invert(_transform.GetWorldMatrix(grid), out var worldToGrid))
            offset = Vector2.TransformNormal(aim, worldToGrid);

        args.Handled = true;
        var now = _timing.CurTime;
        if (control.ReadyAt > now)
            return;

        var forward = FacingTile(offset);
        var depth = Math.Clamp(drill.Depth, 1, 6);
        var rocks = wide
            ? CollectWide(grid, gridComp, first, firstRock, forward, tool, halfWidth: depth >= 6 ? 2 : 1)
            : CollectDeep(grid, gridComp, first, firstRock, forward, tool, depth);

        // A partial charge still mines the front rock first, rather than rejecting the whole swing.
        var count = rocks.Count;
        while (count > 0 && drill.EnergyPerTile * count > mech.Energy)
            count--;

        if (count == 0 || !_mech.TryChangeEnergy(uid, -(drill.EnergyPerTile * count), mech))
        {
            control.ReadyAt = now + TimeSpan.FromSeconds(0.5);
            _popup.PopupEntity(Loc.GetString("clarke-drill-no-charge"), uid, pilot);
            return;
        }

        control.ReadyAt = now + TimeSpan.FromSeconds(drill.Recovery);
        for (var i = 0; i < count; i++)
        {
            var rock = rocks[i];
            if (CanMine(rock, tool))
                _gatherable.Gather(rock, uid);
        }
    }

    private bool TryGetAimedRock(EntityUid mech, EntityUid tool, Vector2 direction, float range,
        out EntityUid rock, out EntityUid grid, out TransformComponent target)
    {
        rock = default;
        grid = default;
        target = default!;
        var origin = _transform.GetMapCoordinates(mech);
        var ray = new CollisionRay(origin.Position, direction, SwingMask);
        // Inspect only the nearest contact. A structure in front must block the drill.
        foreach (var hit in _physics.IntersectRay(origin.MapId, ray, range, mech, false).Take(1))
        {
            if (TryComp<TransformComponent>(hit.HitEntity, out var xform) && xform.Anchored &&
                xform.GridUid is { } candidateGrid && CanMine(hit.HitEntity, tool))
            {
                rock = hit.HitEntity;
                grid = candidateGrid;
                target = xform;
                return true;
            }
        }
        return false;
    }

    private bool TryGetImpact(EntityUid mech, EntityUid tool, IReadOnlyList<EntityUid> hits, Vector2 aim,
        out EntityUid rock, out EntityUid grid, out TransformComponent target)
    {
        rock = default;
        grid = default;
        target = default!;
        var origin = _transform.GetWorldPosition(mech);
        var bestAlignment = float.NegativeInfinity;
        var bestDistance = float.PositiveInfinity;
        // Both light and wide hits in this list have already passed server melee validation.
        foreach (var entity in hits)
        {
            if (!TryComp<TransformComponent>(entity, out var xform) || !xform.Anchored ||
                xform.GridUid is not { } candidateGrid || !CanMine(entity, tool))
                continue;

            var offset = _transform.GetWorldPosition(xform) - origin;
            var distance = offset.LengthSquared();
            var alignment = distance > 0.0001f ? Vector2.Dot(offset, aim) / MathF.Sqrt(distance) : 0f;
            if (alignment < bestAlignment || (alignment == bestAlignment && distance >= bestDistance))
                continue;

            rock = entity;
            grid = candidateGrid;
            target = xform;
            bestAlignment = alignment;
            bestDistance = distance;
        }
        return rock != default;
    }

    private List<EntityUid> CollectDeep(EntityUid grid, MapGridComponent gridComp, Vector2i first, EntityUid firstRock,
        Vector2i step, EntityUid tool, int depth)
    {
        var rocks = new List<EntityUid>(depth) { firstRock };
        var tile = first;
        for (var i = 1; i < depth; i++)
        {
            tile += step;
            if (FindRock(grid, gridComp, tile, tool) is not { } rock || rocks.Contains(rock))
                break;
            rocks.Add(rock);
        }
        return rocks;
    }

    private List<EntityUid> CollectWide(EntityUid grid, MapGridComponent gridComp, Vector2i first, EntityUid firstRock,
        Vector2i forward, EntityUid tool, int halfWidth)
    {
        // Trace the continuous front row, then one tile behind each opened lane.
        var front = new List<(Vector2i Tile, EntityUid Rock)> { (first, firstRock) };
        var side = new Vector2i(-forward.Y, forward.X);
        AddSide(side);
        AddSide(new Vector2i(-side.X, -side.Y));

        var rocks = new List<EntityUid>(front.Count * 2);
        foreach (var (_, rock) in front)
        {
            if (!rocks.Contains(rock))
                rocks.Add(rock);
        }

        foreach (var (tile, _) in front)
        {
            if (FindRock(grid, gridComp, tile + forward, tool) is { } rear && !rocks.Contains(rear))
                rocks.Add(rear);
        }
        return rocks;

        void AddSide(Vector2i step)
        {
            var tile = first;
            for (var i = 0; i < halfWidth; i++)
            {
                tile += step;
                if (FindRock(grid, gridComp, tile, tool) is not { } rock)
                    break;
                front.Add((tile, rock));
            }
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

    private EntityUid? FindRock(EntityUid grid, MapGridComponent gridComp, Vector2i tile, EntityUid tool)
    {
        EntityUid? rock = null;
        foreach (var entity in _maps.GetAnchoredEntities(grid, gridComp, tile))
        {
            if (CanMine(entity, tool))
            {
                rock ??= entity;
                continue;
            }

            // Empty cells and tiles blocked by a structure end the pass.
            if (TryComp<PhysicsComponent>(entity, out var physics) && physics.CanCollide &&
                TryComp<FixturesComponent>(entity, out var fixtures) && fixtures.Fixtures.Values.Any(fixture => fixture.Hard))
                return null;
        }
        return rock;
    }
}
