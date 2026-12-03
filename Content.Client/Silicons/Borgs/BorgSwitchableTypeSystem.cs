using Content.Shared.Movement.Components;
using Content.Shared.Silicons.Borgs;
using Content.Shared.Silicons.Borgs.Components;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.Prototypes;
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
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BorgSwitchableTypeComponent, AfterAutoHandleStateEvent>(AfterStateHandler);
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

    protected override void UpdateEntityAppearance(
        Entity<BorgSwitchableTypeComponent> entity,
        BorgTypePrototype prototype,
        BorgSubtypePrototype subtypePrototype)
    {
        var bodyState = subtypePrototype.BodyState ?? prototype.SpriteBodyState;
        var hasMindState = subtypePrototype.HasMindState ?? prototype.SpriteHasMindState;
        var noMindState = subtypePrototype.NoMindState ?? prototype.SpriteNoMindState;
        var toggleLightState = subtypePrototype.ToggleLightState ?? prototype.SpriteToggleLightState;

        if (TryComp(entity, out SpriteComponent? sprite))
        {
            var rsiPath = SpriteSpecifierSerializer.TextureRoot / subtypePrototype.SpritePath;
            if (_resourceCache.TryGetResource<RSIResource>(rsiPath, out var resource))
            {
                _sprite.LayerSetRsi((entity, sprite), BorgVisualLayers.Body, resource.RSI, bodyState);
                _sprite.LayerSetRsi((entity, sprite), BorgVisualLayers.Light, resource.RSI, subtypePrototype.NoMindState ?? bodyState);
                _sprite.LayerSetRsi((entity, sprite), BorgVisualLayers.LightStatus, resource.RSI, toggleLightState);
            }
            _sprite.LayerSetRsiState((entity, sprite), BorgVisualLayers.Body, bodyState);
            _sprite.LayerSetRsiState((entity, sprite), BorgVisualLayers.LightStatus, bodyState);
            _sprite.LayerSetRsiState((entity, sprite), BorgVisualLayers.LightStatus, toggleLightState);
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

        if (!subtypePrototype.DisableMovementVisuals && prototype.SpriteBodyMovementState is { } movementState)
        {
            var spriteMovement = EnsureComp<SpriteMovementComponent>(entity);
            spriteMovement.NoMovementLayers.Clear();
            spriteMovement.NoMovementLayers["movement"] = new PrototypeLayerData
            {
                State = bodyState,
            };
            spriteMovement.MovementLayers.Clear();
            spriteMovement.MovementLayers["movement"] = new PrototypeLayerData
            {
                State = movementState,
            };
        }
        else
        {
            RemComp<SpriteMovementComponent>(entity);
        }

        base.UpdateEntityAppearance(entity, prototype, subtypePrototype);
        if (HasComp<SiliconRestingComponent>(entity.Owner))
        {
            _restingVisualizer.Refresh(
                entity.Owner,
                overrideResting: true);
        }
    }
}
