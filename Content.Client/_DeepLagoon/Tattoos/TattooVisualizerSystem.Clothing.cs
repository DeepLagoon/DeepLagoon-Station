using System.Linq;
using System.Text;
using Content.Client.Inventory;
using Content.Client._DeepLagoon.BodyCustomization;
using Content.Shared.Clothing;
using Content.Shared.Humanoid;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Graphics.RSI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._DeepLagoon.Tattoos;

public sealed partial class TattooVisualizerSystem
{
    private const int CoverageFrameLimit = 256;
    private readonly Dictionary<(RSI.State State, int Direction, int Frame), Image<Rgba32>> _coverageFrames = new();
    private readonly List<EntityUid> _clothingRefresh = new();

    private void OnEquipmentVisualsUpdated(EquipmentVisualsUpdatedEvent args)
        => MarkClothingDirty(args.Equipee);

    private void MarkClothingDirty(EntityUid uid)
    {
        if (_visuals.TryGetValue(uid, out var visuals)) visuals.MaskDirty = true;
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        // Only tattoo owners are visited. Static clothing does no raster work between equipment changes.
        foreach (var (uid, visuals) in _visuals)
        {
            if (visuals.MaskDirty) _clothingRefresh.Add(uid);
            else if (visuals.AnimatedClothing && TryComp<HumanoidAppearanceComponent>(uid, out var humanoid)
                && TryComp<SpriteComponent>(uid, out var sprite))
                RefreshClothingMasks(uid, humanoid, sprite, visuals);
        }
        // Equipping can hide anatomy; undressing can expose it again. Refresh its skin mask too.
        // Do this outside dictionary enumeration because Refresh may replace an owner's visuals.
        foreach (var uid in _clothingRefresh)
            if (TryComp<HumanoidAppearanceComponent>(uid, out var humanoid) && TryComp<SpriteComponent>(uid, out var sprite))
                Refresh(uid, humanoid, sprite);
        _clothingRefresh.Clear();
    }

    private Image<Rgba32> CoverageFrame(RSI.State state, int direction, int frame)
    {
        var key = (state, direction, frame);
        if (!_coverageFrames.TryGetValue(key, out var image))
            _coverageFrames.Add(key, image = TattooSpriteFrames.Read(state, direction, frame));
        return image;
    }

    private void RefreshClothingMasks(EntityUid uid, HumanoidAppearanceComponent humanoid, SpriteComponent sprite, Visuals visuals)
    {
        var fitting = EntityManager.System<ClothingBodyFitSystem>();
        var clothes = TattooClothingCoverage.Layers(sprite, CompOrNull<InventorySlotsComponent>(uid));
        var signature = new StringBuilder().Append(F(sprite.Color.A));
        visuals.AnimatedClothing = false;
        void Append(SpriteComponent.Layer layer)
        {
            var state = layer.ActualState!;
            signature.Append('|').Append(state.RSI.Path).Append('/').Append(state.StateId)
                .Append('/').Append(layer.AnimationFrame).Append('/').Append(layer.Scale).Append('/').Append(layer.Offset)
                .Append('/').Append(layer.Rotation).Append('/').Append(layer.DirOffset).Append('/').Append(F(layer.Color.A));
            visuals.AnimatedClothing |= state.DelayCount > 1;
        }
        foreach (var garment in clothes.OrderBy(garment => garment.Key))
        {
            signature.Append('|').Append(garment.Key).Append(':').Append(garment.Index)
                .Append(':').Append(fitting.CoverageRevision(uid, garment.Layer));
            Append(garment.Layer);
            if (sprite.LayerMapTryGet(garment.Key + "-displacement", out var displacement) &&
                sprite[displacement] is SpriteComponent.Layer { Visible: true, ActualState: not null } map) Append(map);
        }
        var key = signature.ToString();
        visuals.MaskDirty = false;
        if (key == visuals.MaskKey) return;
        visuals.MaskKey = key;
        foreach (var group in visuals.MaskBindings.GroupBy(binding => (binding.Part, binding.Direction)))
        {
            if (!TattooBodyPreview.TrySource(humanoid, sprite, _prototypes, group.Key.Part, out var source)) continue;
            var inkIndex = visuals.Layers.Where(layer => layer.Part == group.Key.Part)
                .Select(layer => sprite.LayerMapGet(layer.Key)).Min();
            var enabled = clothes.Any(garment => garment.Index < inkIndex);
            OwnedTexture? texture = null;
            if (enabled)
            {
                using var mask = TattooClothingCoverage.Read(uid, sprite, source, inkIndex, group.Key.Direction, clothes, fitting, CoverageFrame);
                texture = (OwnedTexture)Texture.LoadFromImage(mask, "tattoo-clothing", new TextureLoadParameters
                { Srgb = false, SampleParameters = new TextureSampleParameters { Filter = false } });
            }
            foreach (var binding in group)
            foreach (var shader in new[] { binding.Ink, binding.Guard })
            {
                shader.SetParameter("clothingMaskEnabled", enabled ? 1f : 0f);
                shader.SetParameter("clothingMask", texture ?? binding.Fallback);
            }
            if (visuals.Masks.Remove(group.Key, out var previous)) previous.Dispose();
            if (texture != null) visuals.Masks.Add(group.Key, texture);
        }
        // Evict after all compositing, so a frame cannot be disposed while a mask is sampling it.
        foreach (var entry in _coverageFrames.Take(Math.Max(0, _coverageFrames.Count - CoverageFrameLimit)).ToArray())
        { _coverageFrames.Remove(entry.Key); entry.Value.Dispose(); }
    }
}
