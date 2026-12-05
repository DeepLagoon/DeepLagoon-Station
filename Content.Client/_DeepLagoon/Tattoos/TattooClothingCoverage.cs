using System.Linq;
using Content.Client.Inventory;
using Content.Client._DeepLagoon.BodyCustomization;
using Content.Shared.Humanoid;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics.RSI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._DeepLagoon.Tattoos;

/// <summary>Clothing opacity in the tattoo's skin coordinates; transparent cut-outs remain open.</summary>
public static class TattooClothingCoverage
{
    public readonly record struct Garment(string Key, int Index, SpriteComponent.Layer Layer);

    public static List<Garment> Layers(SpriteComponent sprite, InventorySlotsComponent? inventory)
    {
        var result = new List<Garment>();
        if (inventory == null) return result;
        var background = sprite.LayerMapTryGet(HumanoidVisualLayers.Chest, out var chest) ? chest : -1;
        foreach (var key in inventory.VisualLayerKeys.Values.SelectMany(keys => keys).Distinct())
            if (!key.EndsWith("-displacement") && sprite.LayerMapTryGet(key, out var index) &&
                sprite[index] is SpriteComponent.Layer { Visible: true, ActualState: { } state, CopyToShaderParameters: null } layer &&
                index > background && layer.Color.A > 0 && state.Size.X <= 128 && state.Size.Y <= 128 && state.DelayCount <= 64)
                result.Add(new(key, index, layer));
        return result;
    }

    public static Image<Rgba32> Read(EntityUid uid, SpriteComponent sprite, int skinIndex, int inkIndex, int direction,
        List<Garment> clothes, ClothingBodyFitSystem fitting, Func<RSI.State, int, int, Image<Rgba32>> frames)
    {
        var skin = (SpriteComponent.Layer)sprite[skinIndex];
        var state = skin.ActualState!;
        var result = new Image<Rgba32>(state.Size.X, state.Size.Y);
        // DirOffset selects the texture frame, not the draw matrix (as in SpriteSystem.Render).
        skin.GetLayerDrawMatrix(skin.ActualState!.RsiDirections == RsiDirectionType.Dir1
            ? RsiDirection.South : unchecked((RsiDirection)direction), out var matrix);
        foreach (var garment in clothes)
        {
            // Equipment above the ink already covers it during normal compositing. Mask only
            // garments crossed by an anatomy overlay, avoiding double opacity on sheer fabric.
            // Anatomy can raise hands above their gloves too. Their current skin index is
            // not a lower bound for clothing coverage; Layers already excludes background gear.
            if (garment.Index >= inkIndex) continue;
            using var image = fitting.ReadCoverageFrame(uid, sprite, garment.Key, garment.Layer, direction, frames, out var scale);
            var layer = new SpriteComponent.Layer(garment.Layer, sprite) { Scale = scale };
            TattooBodyPreview.CompositeFrame(result, image, layer,
                layer.ActualState!.RsiDirections == RsiDirectionType.Dir1 ? 0 : direction, matrix, sprite);
        }
        return result;
    }
}
