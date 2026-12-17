using System.Numerics;
using Content.Shared._DeepLagoon.Mech;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Timing;

namespace Content.Client._DeepLagoon.Mech;

/// <summary>Renders the Bastion's frontal arc in the same local frame as its collision wedges.</summary>
public sealed class DurandBastionVisualSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlays.AddOverlay(new BastionOverlay(EntityManager, _transform, _timing));
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<BastionOverlay>();
        base.Shutdown();
    }

    private sealed class BastionOverlay(IEntityManager entities, TransformSystem transform, IGameTiming timing) : Overlay
    {
        private const float Radius = DurandBastionBarrierComponent.Radius;
        private const float Angle = DurandBastionBarrierComponent.HalfAngle;
        private const float HalfThickness = DurandBastionBarrierComponent.Thickness * 0.5f;
        private const int Segments = DurandBastionBarrierComponent.Segments;
        private static readonly Box2 ArcBounds = new(-1.2f, 0.4f, 1.2f, 1.2f);

        private readonly Vector2[] _bandVertices = new Vector2[Segments * 6];

        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

        protected override void Draw(in OverlayDrawArgs args)
        {
            var handle = args.WorldHandle;
            var previousTransform = handle.GetTransform();
            var previousShader = handle.GetShader();
            var phase = (float) (timing.CurTime.TotalSeconds % 2.1) / 2.1f;
            var pulse = 0.5f + 0.5f * MathF.Sin(phase * 2f * MathF.PI);
            try
            {
                var query = entities.EntityQueryEnumerator<DurandBastionBarrierComponent, TransformComponent>();
                while (query.MoveNext(out var uid, out _, out var xform))
                {
                    if (xform.MapID != args.MapId)
                        continue;

                    var matrix = transform.GetRenderWorldMatrix((uid, xform));
                    if (!args.WorldAABB.Intersects(matrix.TransformBox(ArcBounds)))
                        continue;

                    handle.SetTransform(matrix);
                    handle.UseShader(null);
                    DrawArc(handle, phase, pulse);
                }
            }
            finally
            {
                handle.SetTransform(previousTransform);
                handle.UseShader(previousShader);
            }
        }

        private void DrawArc(DrawingHandleWorld handle, float phase, float pulse)
        {
            var blue = Color.DeepSkyBlue;
            var cyan = Color.Cyan;
            var inner = Radius - HalfThickness;
            var outer = Radius + HalfThickness;

            DrawBand(handle, -Angle, Angle, inner - 0.055f, outer + 0.055f, Segments, blue.WithAlpha(0.15f));
            DrawBand(handle, -Angle, Angle, inner, outer, Segments, blue.WithAlpha(0.28f + 0.07f * pulse));
            DrawBand(handle, -Angle, Angle, inner, inner + 0.021f, Segments, cyan.WithAlpha(0.65f));
            DrawBand(handle, -Angle, Angle, Radius - 0.010f, Radius + 0.010f, Segments, cyan.WithAlpha(0.5f));
            DrawBand(handle, -Angle, Angle, outer - 0.028f, outer, Segments, cyan.WithAlpha(0.87f));

            // A short bright segment moves along the arc without making the whole shield flash.
            var glint = -Angle + 2f * Angle * phase;
            DrawBand(handle, MathF.Max(-Angle, glint - 0.15f), MathF.Min(Angle, glint + 0.15f),
                outer - 0.028f, outer, 4, Color.White.WithAlpha(0.72f));
        }

        private void DrawBand(DrawingHandleWorld handle, float start, float end,
            float inner, float outer, int segments, Color tint)
        {
            for (var i = 0; i < segments; i++)
            {
                var a = start + (end - start) * i / segments;
                var b = start + (end - start) * (i + 1) / segments;
                var innerA = DurandBastionBarrierComponent.LocalPoint(a, inner);
                var outerA = DurandBastionBarrierComponent.LocalPoint(a, outer);
                var outerB = DurandBastionBarrierComponent.LocalPoint(b, outer);
                var innerB = DurandBastionBarrierComponent.LocalPoint(b, inner);
                var k = i * 6;
                _bandVertices[k] = innerA;
                _bandVertices[k + 1] = outerB;
                _bandVertices[k + 2] = outerA;
                _bandVertices[k + 3] = innerA;
                _bandVertices[k + 4] = innerB;
                _bandVertices[k + 5] = outerB;
            }

            var vertices = new ReadOnlySpan<Vector2>(_bandVertices, 0, segments * 6);
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, vertices, tint);
        }
    }
}
