using System.Numerics;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Graphics.RSI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._DeepLagoon.BodyCustomization;

public sealed partial class ClothingBodyFitSystem
{
    public long CoverageRevision(EntityUid uid, SpriteComponent.Layer layer)
    {
        if (_fits.TryGetValue(uid, out var fits))
            foreach (var fit in fits)
                if (ReferenceEquals(fit.Layer, layer)) return fit.Map.CoverageId;
        return 0;
    }

    /// <summary>Samples the same inverse map as the garment shader, without reading GPU memory.</summary>
    public Image<Rgba32> ReadCoverageFrame(EntityUid uid, SpriteComponent sprite, string key,
        SpriteComponent.Layer layer, int worldDirection, Func<RSI.State, int, int, Image<Rgba32>> read,
        out Vector2 scale)
    {
        var state = layer.ActualState!;
        var direction = DirectionFor(layer, state, worldDirection);
        var source = read(state, direction, Math.Clamp(layer.AnimationFrame, 0, state.DelayCount - 1));
        scale = layer.Scale;
        if (_fits.TryGetValue(uid, out var fits))
            foreach (var fit in fits)
                if (ReferenceEquals(fit.Layer, layer) && fit.Map.Sampling is { } sampling)
                {
                    scale = fit.Scale;
                    var height = sampling.Height / state.Icons.Length;
                    var result = new Image<Rgba32>(sampling.Width, height);
                    var points = sampling.GetPixelSpan(); var pixels = source.GetPixelSpan(); var output = result.GetPixelSpan();
                    for (var y = 0; y < height; y++)
                    for (var x = 0; x < sampling.Width; x++)
                    {
                        var point = points[(direction * height + y) * sampling.Width + x];
                        if (point.R >= source.Width || point.G >= source.Height) continue;
                        var pixel = pixels[point.G * source.Width + point.R];
                        pixel.A = (byte)(pixel.A * point.A / 255);
                        output[y * result.Width + x] = pixel;
                    }
                    return result;
                }
        if (sprite.LayerMapTryGet(key + "-displacement", out var index) &&
            sprite[index] is SpriteComponent.Layer { Visible: true, ActualState: { } displacementState } displacement)
        {
            var map = read(displacementState, DirectionFor(displacement, displacementState, worldDirection),
                Math.Clamp(displacement.AnimationFrame, 0, displacementState.DelayCount - 1));
            var result = new Image<Rgba32>(source.Width, source.Height);
            var points = map.GetPixelSpan(); var pixels = source.GetPixelSpan(); var output = result.GetPixelSpan();
            for (var y = 0; y < source.Height; y++)
            for (var x = 0; x < source.Width; x++)
            {
                var point = points[y * map.Height / source.Height * map.Width + x * map.Width / source.Width];
                var sx = x + point.R - 128; var sy = y + point.G - 128;
                if (sx < 0 || sy < 0 || sx >= source.Width || sy >= source.Height) continue;
                var pixel = pixels[sy * source.Width + sx]; pixel.A = (byte)(pixel.A * point.A / 255);
                output[y * result.Width + x] = pixel;
            }
            return result;
        }
        return source.Clone();
    }
}
