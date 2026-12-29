using Content.Shared._Arcane.SiliconStanding;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.GameObjects;

namespace Content.Client.Movement.Systems;

/// <summary>
/// Controls the switching of motion and standing still animation
/// </summary>
public sealed partial class ClientSpriteMovementSystem : SharedSpriteMovementSystem
{
    [Dependency] private SpriteSystem _sprite = default!;

    private EntityQuery<SpriteComponent> _spriteQuery;

    public override void Initialize()
    {
        base.Initialize();

        _spriteQuery = GetEntityQuery<SpriteComponent>();

        SubscribeLocalEvent<SpriteMovementComponent, AfterAutoHandleStateEvent>(OnAfterAutoHandleState);
    }

    private void OnAfterAutoHandleState(Entity<SpriteMovementComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (_spriteQuery.TryGetComponent(ent, out var sprite) && !HasComp<SiliconRestingComponent>(ent))
            ApplyLayers(ent, sprite);
    }

    public void ApplyLayers(Entity<SpriteMovementComponent> ent, SpriteComponent sprite)
    {
        var layers = ent.Comp.IsMoving ? ent.Comp.MovementLayers : ent.Comp.NoMovementLayers;
        foreach (var (layer, state) in layers)
        {
            _sprite.LayerSetData((ent.Owner, sprite), layer, state);
        }
    }
}
