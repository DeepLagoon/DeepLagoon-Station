using Content.Shared.Construction;
using Content.Shared.Construction.Conditions;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;

namespace Content.Shared._DeepLagoon.Construction;

/// <summary>Placement is independent of movement, projectile and interaction collision masks.</summary>
[RegisterComponent]
public sealed partial class ConsolePlacementComponent : Component
{
    [DataField] public ConsolePlacementKind Kind = ConsolePlacementKind.Floor;
}

public enum ConsolePlacementKind : byte
{
    None,
    Tabletop,
    Floor,
    Machine,
}

[DataDefinition]
public sealed partial class ConsoleTileFree : IConstructionCondition
{
    public const string Message = "dl-construction-console-tile-occupied";
    [DataField] public bool Tabletop;

    public bool Condition(EntityUid user, EntityCoordinates location, Direction direction)
        => IoCManager.Resolve<IEntityManager>().System<ConsolePlacementSystem>()
            .CanPlace(location, Tabletop ? ConsolePlacementKind.Tabletop : ConsolePlacementKind.Floor);

    public ConstructionGuideEntry GenerateGuideEntry() => new() { Localization = Message };
}

public sealed class ConsolePlacementSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public ConsolePlacementKind Kind(EntityPrototype? prototype)
    {
        var factory = EntityManager.ComponentFactory;
        if (prototype == null || !prototype.TryComp<ConsolePlacementComponent>(out var placement, factory))
            return ConsolePlacementKind.None;

        if (placement.Kind != ConsolePlacementKind.Machine)
            return placement.Kind;

        // BaseMachine also has small appliances and wall-mounted descendants.
        // Use the prototype footprint even when a machine is temporarily non-colliding.
        if (prototype.TryComp<FixturesComponent>(out var fixtures, factory) &&
            (SharedPhysicsSystem.GetHardCollision(fixtures).Layer &
             (int) (CollisionGroup.LowImpassable | CollisionGroup.Impassable)) != 0)
            return ConsolePlacementKind.Floor;

        return ConsolePlacementKind.None;
    }

    public bool CanPlace(EntityCoordinates location, ConsolePlacementKind kind, EntityUid? ignore = null)
    {
        if (kind == ConsolePlacementKind.None)
            return true;

        var grid = _transform.GetGrid(location);
        if (!TryComp<MapGridComponent>(grid, out var mapGrid))
        {
            if (!_maps.TryFindGridAt(_transform.ToMapCoordinates(location), out var found, out mapGrid))
                return false;
            grid = found;
        }

        foreach (var other in _maps.GetAnchoredEntities(grid.Value, mapGrid, location))
        {
            if (other == ignore || !HasComp<ConsolePlacementComponent>(other) ||
                TerminatingOrDeleted(other) || EntityManager.IsQueuedForDeletion(other))
                continue;

            var existing = Kind(Prototype(other));
            if (existing == ConsolePlacementKind.Tabletop ||
                kind == ConsolePlacementKind.Tabletop && existing == ConsolePlacementKind.Floor)
                return false;
        }
        return true;
    }
}
