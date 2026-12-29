using Content.Shared.Movement.Components;
using Content.Shared.Silicons.Borgs;
using Content.Shared.Silicons.Borgs.Components;
using Content.Client.Movement.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Content.Client._Arcane.SiliconStanding;
using Content.Shared._Arcane.SiliconStanding;

namespace Content.Client.Silicons.Borgs;

/// <summary>
/// Client side logic for borg type switching. Sets up primarily client-side visual information.
/// </summary>
/// <seealso cref="SharedBorgSwitchableTypeSystem"/>
/// <seealso cref="BorgSwitchableTypeComponent"/>
public sealed partial class BorgSwitchableTypeSystem : SharedBorgSwitchableTypeSystem
{
    [Dependency] private SiliconRestingVisualizerSystem _restingVisualizer = default!;
    [Dependency] private BorgSystem _borgSystem = default!;
    [Dependency] private AppearanceSystem _appearance = default!;
    [Dependency] private ClientSpriteMovementSystem _movement = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BorgSwitchableTypeComponent, AfterAutoHandleStateEvent>(AfterStateHandler);
        SubscribeLocalEvent<BorgSwitchableSubtypeComponent, AfterAutoHandleStateEvent>(AfterSubtypeState);
        SubscribeLocalEvent<BorgSwitchableTypeComponent, ComponentStartup>(OnComponentStartup);
    }

    private void OnComponentStartup(Entity<BorgSwitchableTypeComponent> ent, ref ComponentStartup args)
    {
        UpdateEntityAppearance(ent);
    }

    private void AfterStateHandler(Entity<BorgSwitchableTypeComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        UpdateEntityAppearance(ent);
    }

    private void AfterSubtypeState(Entity<BorgSwitchableSubtypeComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        // Observers can receive the subtype after the chassis type has already been applied.
        if (TryComp<BorgSwitchableTypeComponent>(ent, out var type))
            UpdateEntityAppearance((ent.Owner, type));
    }

    protected override void UpdateEntityAppearance(
        Entity<BorgSwitchableTypeComponent> entity,
        BorgTypePrototype prototype,
        BorgSubtypePrototype subtypePrototype)
    {
        var bodyState = subtypePrototype.BodyState ?? prototype.SpriteBodyState;
        var hasMindState = subtypePrototype.HasMindState ?? prototype.SpriteHasMindState;
        var noMindState = subtypePrototype.NoMindState ?? prototype.SpriteNoMindState;
        var toggleLightState = subtypePrototype.ToggleLightState ?? prototype.SpriteToggleLightState;

        var rsiPath = SpriteSpecifierSerializer.TextureRoot / subtypePrototype.SpritePath;
        if (TryComp(entity, out SpriteComponent? sprite) &&
            _resourceCache.TryGetResource<RSIResource>(rsiPath, out var resource))
        {
            var rsi = resource.RSI;
            _sprite.LayerSetRsi((entity, sprite), BorgVisualLayers.Body, rsi, bodyState);
            _sprite.LayerSetRsi((entity, sprite), BorgVisualLayers.Light, rsi, noMindState);
            _sprite.LayerSetRsi((entity, sprite), BorgVisualLayers.LightStatus, rsi, toggleLightState);

            if (TryComp(entity, out SpriteMovementComponent? movement))
            {
                // Keep the replicated IsMoving flag even when this skin only has idle frames.
                movement.NoMovementLayers.Clear();
                movement.MovementLayers.Clear();
                if (!subtypePrototype.DisableMovementVisuals)
                {
                    AddMovementLayer(movement, rsi, "movement", bodyState,
                        subtypePrototype.BodyMovementState ?? prototype.SpriteBodyMovementState);
                    AddMovementLayer(movement, rsi, "movement_light", hasMindState,
                        subtypePrototype.HasMindMovementState ?? subtypePrototype.NoMindMovementState);
                    AddMovementLayer(movement, rsi, "movement_lightstatus", toggleLightState,
                        subtypePrototype.ToggleLightMovementState);
                    if (movement.IsMoving)
                        _movement.ApplyLayers((entity.Owner, movement), sprite);
                }
            }
        }

        if (TryComp(entity, out BorgChassisComponent? chassis))
        {
            _borgSystem.SetMindStates(
                (entity.Owner, chassis),
                hasMindState,
                noMindState);

            if (TryComp(entity, out AppearanceComponent? appearance))
            {
                // Queue update so state changes apply.
                _appearance.QueueUpdate(entity, appearance);
            }
        }

        base.UpdateEntityAppearance(entity, prototype, subtypePrototype);
        if (HasComp<SiliconRestingComponent>(entity.Owner))
        {
            _restingVisualizer.Refresh(
                entity.Owner,
                overrideResting: true);
        }
    }

    private static void AddMovementLayer(SpriteMovementComponent movement, RSI rsi,
        string layer, string idle, string? moving)
    {
        // The parent type's walk cycle need not exist in the selected subtype's RSI.
        if (moving == null || moving == idle || !rsi.TryGetState(moving, out _))
            return;

        movement.NoMovementLayers[layer] = new PrototypeLayerData { State = idle };
        movement.MovementLayers[layer] = new PrototypeLayerData { State = moving };
    }
}
