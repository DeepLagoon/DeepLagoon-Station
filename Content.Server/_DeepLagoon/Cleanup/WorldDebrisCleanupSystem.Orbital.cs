using Content.Server._DeepLagoon.SpaceEnvironment;
using Content.Server._DeepLagoon.Voyages;
using Content.Server._Mono.Cleanup;
using Content.Server.Physics.Controllers;
using Content.Server.Salvage.Expeditions;
using Content.Shared._DeepLagoon.Salvage;
using Content.Shared._DeepLagoon.SpaceEnvironment;
using Content.Shared.Shuttles.Components;
using Robust.Server.Physics;
using Robust.Shared.Map.Components;

namespace Content.Server._DeepLagoon.Cleanup;

public sealed partial class WorldDebrisCleanupSystem
{
    // MiningFragment alone also identifies expedition ground and player-altered grids.
    // Only the generator can prove a fragment came from a live, ordinary pile.
    private void OnOrbitalSplit(ref PostGridSplitEvent args)
    {
        if (!Enabled || HasComp<WorldDebrisCleanupComponent>(args.OldGrid) ||
            HasComp<WorldDebrisCleanupComponent>(args.Grid) ||
            !TryComp<MapGridComponent>(args.Grid, out var grid) ||
            !EntityManager.System<OrbitalDebrisSystem>().IsOriginalFragment(args.OldGrid, args.Grid, grid, out var map) ||
            !UnclaimedFragment(args.OldGrid, map) || !UnclaimedFragment(args.Grid, map) ||
            Transform(args.Grid).ChildCount != 0)
            return;

        var state = AddComp<WorldDebrisCleanupComponent>(args.Grid);
        state.Origin = Guid.NewGuid();
        state.Fragment = true;
        state.Populated = true;
        state.OrbitalFragment = true;
        state.OrbitalMap = map;
        state.OrbitalRevision = grid.LastTileModifiedTick;
        state.LastActivity = _clock.CurTime;
    }

    // Tick equality alone cannot detect construction within the split tick.
    private static void OnDebrisTilesChanged(Entity<WorldDebrisCleanupComponent> grid, ref TileChangedEvent args)
    {
        if (grid.Comp.OrbitalFragment)
            grid.Comp.OrbitalMap = null;
    }

    private bool UnclaimedFragment(EntityUid uid, EntityUid map) =>
        _age.IsUnclaimedCleanupGrid(uid) && !Linked(uid) &&
        !MetaData(uid).EntityPaused && !HasComp<ShipGridLockComponent>(uid) &&
        !HasComp<PilotedShuttleComponent>(uid) && !HasComp<NpcDroneCleanupComponent>(uid) &&
        !HasComp<ExpeditionGroundComponent>(uid) &&
        Transform(uid).MapUid == map && HasComp<SpaceEnvironmentComponent>(map) &&
        !MetaData(map).EntityPaused && !HasComp<SalvageExpeditionComponent>(map) &&
        !HasComp<SectorExpeditionMapComponent>(map) && !HasComp<ExpeditionGroundComponent>(map) &&
        !HasComp<CleanupImmuneComponent>(map) && !_age.IsKeptGrid(map) &&
        !_chunks.IsStagingMap(map) && !_chunks.IsRetiring(uid);

    // Every destructive recheck, including F7, must remain stricter than normal
    // debris cleanup. Never eject a deposit or reinterpret a loaded grid as junk.
    private bool EmptyOriginalFragment(EntityUid uid, WorldDebrisCleanupComponent state) =>
        state.OrbitalMap is { } map && TryComp<MapGridComponent>(uid, out var grid) &&
        grid.LastTileModifiedTick == state.OrbitalRevision && Transform(uid).ChildCount == 0 &&
        UnclaimedFragment(uid, map) &&
        !EntityManager.System<OrbitalDebrisSystem>().FragmentInView(map, _transform.GetWorldPosition(uid));
}
