using System.Numerics;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._DeepLagoon.Medical;

public sealed class DeepLagoonOrganVisionSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    private DeepLagoonOrganVisionOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new DeepLagoonOrganVisionOverlay();
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_overlay);
        base.Shutdown();
    }
}

public sealed class DeepLagoonOrganVisionOverlay : Overlay
{
    private readonly IEntityManager _entities = IoCManager.Resolve<IEntityManager>();
    private readonly IPlayerManager _player = IoCManager.Resolve<IPlayerManager>();
    private readonly ShaderInstance _eyeMask = IoCManager.Resolve<IPrototypeManager>()
        .Index<ShaderPrototype>("DeepLagoonOrganVisionMask").InstanceUnique();
    private readonly ShaderInstance _brainDistortion = IoCManager.Resolve<IPrototypeManager>()
        .Index<ShaderPrototype>("Drunk").InstanceUnique();
    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _player.LocalEntity is { } uid
            && _entities.TryGetComponent<DeepLagoonOrganFunctionsComponent>(uid, out var functions)
            && (functions.Eyes < 1f || functions.Brain < 0.7f)
            && _entities.TryGetComponent<EyeComponent>(uid, out var eye)
            && args.Viewport.Eye == eye.Eye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (_player.LocalEntity is not { } uid
            || !_entities.TryGetComponent<DeepLagoonOrganFunctionsComponent>(uid, out var functions)
            || !_entities.TryGetComponent<EyeComponent>(uid, out var eye)
            || args.Viewport.Eye != eye.Eye
            || (_entities.TryGetComponent<MobStateComponent>(uid, out var mob) && mob.CurrentState == MobState.Dead))
            return;

        var eyeDamage = Math.Clamp(1f - functions.Eyes, 0f, 1f);
        var brainDamage = Math.Clamp((0.5f - functions.Brain) * 2f, 0f, 1f);
        var handle = args.WorldHandle;
        // Use the existing alcohol shader, not DrunkComponent or the alcohol status.
        var distortion = Math.Clamp((0.7f - functions.Brain) / 0.7f, 0f, 1f);
        if (distortion > 0f && ScreenTexture != null)
        {
            _brainDistortion.SetParameter("SCREEN_TEXTURE", ScreenTexture);
            _brainDistortion.SetParameter("boozePower", 0.55f * distortion);
            handle.UseShader(_brainDistortion);
            handle.DrawRect(args.WorldBounds, Color.White);
            handle.UseShader(null);
        }
        if (eyeDamage > 0f && _entities.TryGetComponent<TransformComponent>(uid, out var xform))
        {
            var viewport = args.Viewport;
            var world = _entities.System<SharedTransformSystem>().GetWorldPosition(xform);
            var center = viewport.WorldToLocal(world);
            var pixelsPerTile = Vector2.Distance(center, viewport.WorldToLocal(world + Vector2.UnitX));
            if (pixelsPerTile > 0f && float.IsFinite(pixelsPerTile))
            {
                // WorldToLocal uses a top-left origin, whereas fragment coordinates use bottom-left.
                var pixelCenter = new Vector2(center.X, viewport.Size.Y - center.Y);
                var farX = MathF.Max(MathF.Abs(center.X), MathF.Abs(viewport.Size.X - center.X));
                var farY = MathF.Max(MathF.Abs(center.Y), MathF.Abs(viewport.Size.Y - center.Y));
                var fullRadius = MathF.Max(2f, MathF.Sqrt(farX * farX + farY * farY) / pixelsPerTile);
                var integrity = Math.Clamp(functions.Eyes, 0f, 1f);
                var radius = 2f + (fullRadius - 2f) * MathF.Pow(integrity, 1.35f);

                _eyeMask.SetParameter("centerPx", pixelCenter);
                _eyeMask.SetParameter("radiusPx", radius * pixelsPerTile);
                _eyeMask.SetParameter("fadePx", 0.45f * pixelsPerTile);
                _eyeMask.SetParameter("outerAlpha", Math.Clamp(eyeDamage * 2f, 0f, 1f));
                _eyeMask.SetParameter("innerAlpha", eyeDamage * 0.12f);
                handle.UseShader(_eyeMask);
                handle.DrawRect(args.WorldAABB, Color.White);
                handle.UseShader(null);
            }
        }

        if (brainDamage > 0f)
            handle.DrawRect(args.WorldAABB, new Color(110, 0, 0, (byte)(brainDamage * 60f)));
    }
}
