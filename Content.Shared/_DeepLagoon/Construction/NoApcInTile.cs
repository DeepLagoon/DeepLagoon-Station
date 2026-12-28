using Content.Shared.Construction;
using Content.Shared.Construction.Conditions;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared._DeepLagoon.Construction;

/// <summary>Both a wall APC and its unfinished frame occupy one mounting position per tile.</summary>
[RegisterComponent]
public sealed partial class WallApcComponent : Component;

[DataDefinition]
public sealed partial class NoApcInTile : IConstructionCondition
{
    public const string Message = "dl-construction-apc-tile-occupied";

    public bool Condition(EntityUid user, EntityCoordinates location, Direction direction)
        => IsFree(IoCManager.Resolve<IEntityManager>(), location);

    public static bool IsFree(IEntityManager entities, EntityCoordinates location)
    {
        var maps = entities.System<SharedMapSystem>();
        var transform = entities.System<SharedTransformSystem>();
        var grid = transform.GetGrid(location);
        // Construction ghosts can supply map-relative coordinates instead of a grid position.
        if (!entities.TryGetComponent<MapGridComponent>(grid, out var gridComp))
        {
            if (!maps.TryFindGridAt(transform.ToMapCoordinates(location), out var found, out gridComp))
                return false;

            grid = found;
        }

        var tile = maps.TileIndicesFor(grid.Value, gridComp, location);
        foreach (var anchored in maps.GetAnchoredEntities(grid.Value, gridComp, tile))
        {
            if (entities.HasComponent<WallApcComponent>(anchored))
                return false;
        }

        return true;
    }

    public ConstructionGuideEntry GenerateGuideEntry() => new() { Localization = Message };
}
