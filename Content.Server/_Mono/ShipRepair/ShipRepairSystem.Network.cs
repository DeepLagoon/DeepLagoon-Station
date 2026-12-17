using System.Numerics;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Whitelist;
using Robust.Shared.GameStates;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.ShipRepair;

public sealed partial class ShipRepairSystem
{
    [Dependency] private SharedHandsSystem _repairHands = default!;
    [Dependency] private IGameTiming _repairTiming = default!;
    [Dependency] private SharedMechEngineeringToolsSystem _repairEngineering = default!;
    [Dependency] private EntityWhitelistSystem _repairPreviewWhitelist = default!;
    private readonly HashSet<EntityUid> _mountedRepairEyes = new();
    private readonly HashSet<EntityUid> _mountedRepairPresent = new();
    private readonly List<EntityUid> _mountedRepairExpired = new();
    private readonly HashSet<NetEntity> _mountedRepairGrids = new();
    private static readonly TimeSpan RepairInterestInterval = TimeSpan.FromSeconds(0.25);
    private TimeSpan _nextRepairInterestUpdate;
    private readonly Dictionary<ICommonSession, HashSet<EntityUid>> _repairInterests = new();
    private readonly HashSet<ICommonSession> _repairViewers = new();
    private readonly HashSet<EntityUid> _nearbyRepairGrids = new();
    private List<Entity<MapGridComponent>> _repairGrids = new();
    private readonly List<ICommonSession> _expiredRepairViewers = new();

    private void InitNetworkInterest()
    {
        SubscribeLocalEvent<ShipRepairDataComponent, ComponentGetStateAttemptEvent>(OnRepairDataStateAttempt);
    }

    private void RefreshMountedRepairEyes()
    {
        _mountedRepairPresent.Clear();
        var pilots = EntityQueryEnumerator<ActorComponent, MechPilotComponent>();
        while (pilots.MoveNext(out var pilot, out _, out _))
        {
            if (!_repairEngineering.TryGetMountedPreviewTool<ShipRepairToolComponent>(pilot, out _, out _, out var tool) ||
                tool.GhostRenderRadius <= 0f)
                continue;

            _mountedRepairPresent.Add(pilot);
            if (_mountedRepairEyes.Add(pilot))
                OnEquip(pilot);
        }

        _mountedRepairExpired.Clear();
        foreach (var pilot in _mountedRepairEyes)
            if (!_mountedRepairPresent.Contains(pilot))
                _mountedRepairExpired.Add(pilot);

        foreach (var pilot in _mountedRepairExpired)
        {
            _mountedRepairEyes.Remove(pilot);
            if (TerminatingOrDeleted(pilot))
                continue;

            if (TryComp<RepairDataEyeComponent>(pilot, out var eye) && eye.MountedPreviewGrids.Count > 0)
            {
                eye.MountedPreviewGrids = new();
                Dirty(pilot, eye);
            }
            OnUnequip(pilot);
        }
    }

    private bool CanPreviewRepairGrid(EntityUid grid, EntityUid? mountedTool)
    {
        if (!TryComp<ShipRepairDataComponent>(grid, out var data))
            return false;

        return mountedTool == null || (!data.ShipyardLocked &&
            (!TryComp<ShipRepairRestrictComponent>(grid, out var restrict) ||
             !_repairPreviewWhitelist.IsWhitelistFail(restrict.ToolWhitelist, mountedTool.Value)));
    }

    private void OnRepairDataStateAttempt(Entity<ShipRepairDataComponent> ent,
        ref ComponentGetStateAttemptEvent args)
    {
        if (args.Player == null || !_repairInterests.TryGetValue(args.Player, out var grids)
                                || !grids.Contains(ent.Owner))
            args.Cancelled = true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_repairTiming.CurTime < _nextRepairInterestUpdate)
            return;
        RefreshMountedRepairEyes();
        _nextRepairInterestUpdate = _repairTiming.CurTime + RepairInterestInterval;
        _repairViewers.Clear();

        var viewers = EntityQueryEnumerator<ActorComponent, RepairDataEyeComponent, TransformComponent>();
        while (viewers.MoveNext(out var uid, out var actor, out var eye, out var xform))
        {
            var range = 0f;
            var origin = uid;
            var originTransform = xform;
            EntityUid? mountedTool = null;
            if (_repairEngineering.TryGetPreviewChassis(uid, out _))
            {
                if (_repairEngineering.TryGetMountedPreviewTool<ShipRepairToolComponent>(uid, out var chassis, out var selected, out var tool) &&
                    tool.GhostRenderRadius > 0f)
                {
                    mountedTool = selected;
                    origin = chassis;
                    originTransform = Transform(chassis);
                    range = MathF.Max(4f, tool.GhostRenderRadius);
                }
            }
            else
            {
                foreach (var hand in _repairHands.EnumerateHands(uid))
                {
                    if (!HasComp<MechEngineeringPoweredToolComponent>(hand.HeldEntity) &&
                        TryComp<ShipRepairToolComponent>(hand.HeldEntity, out var tool))
                        range = MathF.Max(range, MathF.Max(4f, tool.GhostRenderRadius));
                }
            }
            if (range <= 0f || originTransform.MapUid == null)
                continue;

            var session = actor.PlayerSession;
            _repairViewers.Add(session);
            if (!_repairInterests.TryGetValue(session, out var interested))
                _repairInterests.Add(session, interested = new HashSet<EntityUid>());

            _nearbyRepairGrids.Clear();
            _repairGrids.Clear();
            var position = _transform.GetMapCoordinates(origin, originTransform);
            _map.FindGridsIntersecting(position.MapId,
                Box2.CenteredAround(position.Position, new Vector2(range * 2f)), ref _repairGrids,
                approx: true, includeMap: false);
            foreach (var grid in _repairGrids)
            {
                if (CanPreviewRepairGrid(grid, mountedTool))
                    _nearbyRepairGrids.Add(grid);
            }
            // The shared repair tool also targets its own grid, including a missing edge tile.
            if (originTransform.GridUid is { } ownGrid && CanPreviewRepairGrid(ownGrid, mountedTool))
                _nearbyRepairGrids.Add(ownGrid);

            foreach (var grid in _nearbyRepairGrids)
            {
                if (interested.Add(grid))
                {
                    // A newly interested receiver may have ACKed far beyond this static
                    // snapshot's last modification. Make the first delivery eligible again.
                    Dirty(grid, Comp<ShipRepairDataComponent>(grid));
                }
            }
            interested.IntersectWith(_nearbyRepairGrids);
            if (mountedTool != null)
            {
                _mountedRepairGrids.Clear();
                foreach (var grid in _nearbyRepairGrids)
                    _mountedRepairGrids.Add(GetNetEntity(grid));

                if (!eye.MountedPreviewGrids.SetEquals(_mountedRepairGrids))
                {
                    eye.MountedPreviewGrids = new(_mountedRepairGrids);
                    Dirty(uid, eye);
                }
            }
        }

        _expiredRepairViewers.Clear();
        foreach (var session in _repairInterests.Keys)
        {
            if (!_repairViewers.Contains(session))
                _expiredRepairViewers.Add(session);
        }
        foreach (var session in _expiredRepairViewers)
            _repairInterests.Remove(session);
    }
}
