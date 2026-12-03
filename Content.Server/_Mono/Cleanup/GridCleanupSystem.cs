using Content.Server.Cargo.Systems;
using Content.Server.Power.Components;
using Content.Shared._Mono.CCVar;
using Content.Shared.Power.Components;
using Content.Shared.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.Cleanup;

/// <summary>
/// This system cleans up small grid fragments that have less than a specified number of tiles after a delay.
/// </summary>
public sealed partial class GridCleanupSystem : BaseCleanupSystem<MapGridComponent>
{
    [Dependency] private CleanupHelperSystem _cleanup = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private PricingSystem _pricing = default!;
    [Dependency] private Content.Server._DeepLagoon.Cleanup.AgeCleanupSystem _ageCleanup = default!;
    private SharedMapSystem _map => Robust.Shared.IoC.IoCManager.Resolve<Robust.Shared.GameObjects.IEntityManager>().System<SharedMapSystem>();

    private float _maxDistance;
    private float _maxValue;
    private int _aggressiveTiles;
    private TimeSpan _duration;

    private HashSet<Entity<ApcComponent>> _apcList = new();

    private EntityQuery<BatteryComponent> _batteryQuery;
    private EntityQuery<CleanupImmuneComponent> _immuneQuery;

    public override void Initialize()
    {
        base.Initialize();

        _batteryQuery = GetEntityQuery<BatteryComponent>();
        _immuneQuery = GetEntityQuery<CleanupImmuneComponent>();

        Subs.CVar(_cfg, MonoCVars.GridCleanupDistance, val => _maxDistance = val, true);
        Subs.CVar(_cfg, MonoCVars.GridCleanupMaxValue, val => _maxValue = val, true);
        Subs.CVar(_cfg, MonoCVars.GridCleanupDuration, val => _duration = TimeSpan.FromSeconds(val), true);
        Subs.CVar(_cfg, MonoCVars.GridCleanupAggressiveTiles, val => _aggressiveTiles = val, true);
        InitializeAppraisal();
    }

    protected override bool ShouldEntityCleanup(EntityUid uid) => ShouldCleanupGrid(uid);

    internal bool ShouldCleanupGrid(EntityUid uid)
    {
        if (TryComp<Content.Server._DeepLagoon.Cleanup.NpcDroneCleanupComponent>(uid, out var drone) && drone.Defeated)
            return _ageCleanup.IsDue(uid);
        if (!TryPrepareCleanup(uid, out var state, out var scale))
            return false;
        if (!state.IgnorePrice && _pricing.AppraiseGrid(uid) > _maxValue)
        {
            state.CleanupAccumulator = TimeSpan.Zero;
            return false;
        }
        return AdvanceCleanupTimer(state, scale);
    }

    private bool TryPrepareCleanup(EntityUid uid, out GridCleanupGridComponent state, out float scale)
    {
        state = default!;
        scale = 0;
        if (!TryComp<MetaDataComponent>(uid, out var metadata) || metadata.EntityPaused ||
            metadata.EntityLifeStage >= EntityLifeStage.Terminating || EntityManager.IsQueuedForDeletion(uid) ||
            EntityManager.System<Content.Server._DeepLagoon.Performance.StagedMapDeletionSystem>().IsPending(uid))
            return false;
        var xform = Transform(uid);
        // if we somehow lost it
        if (!TryComp<MapGridComponent>(uid, out var grid) || !TryComp<PhysicsComponent>(uid, out var body))
            return false;

        var parent = xform.ParentUid;

        state = EnsureComp<GridCleanupGridComponent>(uid);

        var tiles = body.FixturesMass / ShuttleSystem.TileDensityMultiplier;
        scale = MathF.Min(tiles / _aggressiveTiles, 1f);

        if (HasComp<MapComponent>(uid) // if we're a planetmap ignore
            || HasComp<MapGridComponent>(parent) // do not delete anything on planetmaps either
            || _immuneQuery.HasComp(uid)
            || !state.IgnoreIFF && TryComp<IFFComponent>(uid, out var iff) && (iff.Flags & IFFFlags.HideLabel) == 0 // delete only if IFF off
            || _cleanup.HasNearbyPlayers(xform.Coordinates, state.DistanceOverride ?? _maxDistance * scale * scale) // square it
            || !state.IgnorePowered && HasPoweredAPC((uid, xform))) // don't delete if it has powered APCs
        {
            state.CleanupAccumulator = TimeSpan.FromSeconds(0);
            return false;
        }
        return true;
    }

    private bool AdvanceCleanupTimer(GridCleanupGridComponent state, float scale)
    {
        if (state.CleanupAccumulator < _duration)
        {
            state.CleanupAccumulator += _cleanupInterval * state.CleanupAcceleration / scale;
            return false;
        }

        return true;
    }

    bool HasPoweredAPC(Entity<TransformComponent> grid)
    {
        _apcList.Clear();
        var worldAABB = _lookup.GetWorldAABB(grid, grid.Comp);

        _lookup.GetEntitiesIntersecting<ApcComponent>(grid.Comp.MapID, worldAABB, _apcList);

        foreach (var apc in _apcList)
        {
            // charge check should ideally be a comparision to 0f but i don't trust that
            if (_batteryQuery.TryComp(apc, out var battery)
                && battery.CurrentCharge > battery.MaxCharge * 0.01f
                && apc.Comp.MainBreakerEnabled // if it's disabled consider it depowered
            )
                return true;
        }
        return false;
    }
}
