using System.Numerics;
using System.Linq;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client.Humanoid;

public sealed partial class HumanoidAppearanceSystem : SharedHumanoidAppearanceSystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private MarkingManager _markingManager = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ProstheticSpriteCache _prosthetics = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HumanoidAppearanceComponent, AfterAutoHandleStateEvent>(OnHandleState);
    }

    private void OnHandleState(EntityUid uid, HumanoidAppearanceComponent component, ref AfterAutoHandleStateEvent args)
    {
        UpdateSprite(component, Comp<SpriteComponent>(uid));
    }

    private void UpdateSprite(HumanoidAppearanceComponent component, SpriteComponent sprite)
    {
        // Markings must be rebuilt against native anchors before exposed anatomy raises the hands.
        EntityManager.System<Content.Client._DeepLagoon.BodyCustomization.BodyCustomizationVisualizerSystem>().RestoreLayerOrder(sprite.Owner, sprite);
        UpdateLayers(component, sprite);
        ApplyMarkingSet(component, sprite);
        EntityManager.System<Content.Client._DeepLagoon.BodyCustomization.BodyCustomizationVisualizerSystem>().Refresh(sprite.Owner, component, sprite);
        EntityManager.System<Content.Client._DeepLagoon.Tattoos.TattooVisualizerSystem>().Refresh(sprite.Owner, component, sprite);

        sprite[sprite.LayerMapReserveBlank(HumanoidVisualLayers.Eyes)].Color = component.EyeColor;
        var plantigrade = UsesPlantigradeClothing(component);
        if (component.ClientOldPlantigradeLegs != plantigrade)
        {
            component.ClientOldPlantigradeLegs = plantigrade;
            EntityManager.System<Content.Client.Clothing.ClientClothingSystem>().RefreshLegShape(sprite.Owner);
        }
    }

    public bool UsesPlantigradeClothing(HumanoidAppearanceComponent humanoid)
    {
        var species = _prototypeManager.Index(humanoid.Species);
        return species.MarkingLegShape
            ? !_markingManager.HasDigitigradeLegs(humanoid.MarkingSet)
            : humanoid.PlantigradeLegs && species.PlantigradeSprites != null;
    }

    private static bool IsHidden(HumanoidAppearanceComponent humanoid, HumanoidVisualLayers layer)
        => humanoid.HiddenLayers.ContainsKey(layer) || humanoid.PermanentlyHidden.Contains(layer);

    private void UpdateLayers(HumanoidAppearanceComponent component, SpriteComponent sprite)
    {
        var oldLayers = new HashSet<HumanoidVisualLayers>(component.BaseLayers.Keys);
        component.BaseLayers.Clear();

        // add default species layers
        var speciesProto = _prototypeManager.Index(component.Species);
        var baseSprites = _prototypeManager.Index<HumanoidSpeciesBaseSpritesPrototype>(speciesProto.SpriteSet);
        var legSprites = component.PlantigradeLegs && speciesProto.PlantigradeSprites is { } legSet
            ? _prototypeManager.Index(legSet) : null;
        foreach (var (key, id) in baseSprites.Sprites)
        {
            oldLayers.Remove(key);
            if (!component.CustomBaseLayers.ContainsKey(key))
                SetLayerData(component, sprite, key,
                    baseSprites.ResolveLayer(component, key, legSprites?.Sprites.GetValueOrDefault(key, id) ?? id), sexMorph: true);
        }

        // add custom layers
        foreach (var (key, info) in component.CustomBaseLayers)
        {
            oldLayers.Remove(key);
            // Shitmed Change: For whatever reason these weren't actually ignoring the skin color as advertised.
            var nativeId = legSprites?.Sprites.GetValueOrDefault(key) ?? baseSprites.Sprites.GetValueOrDefault(key);
            if (nativeId != null)
                nativeId = baseSprites.ResolveLayer(component, key, nativeId);
            SetLayerData(component, sprite, key, info.Id, color: info.Color, overrideSkin: true, nativeId: nativeId);
        }

        // hide old layers
        // TODO maybe just remove them altogether?
        foreach (var key in oldLayers)
        {
            if (sprite.LayerMapTryGet(key, out var index))
                sprite[index].Visible = false;
        }
    }

    private void SetLayerData(
        HumanoidAppearanceComponent component,
        SpriteComponent sprite,
        HumanoidVisualLayers key,
        string? protoId,
        bool sexMorph = false,
        Color? color = null,
        bool overrideSkin = false, // Shitmed Change
        string? nativeId = null)
    {
        var layerIndex = sprite.LayerMapReserveBlank(key);
        var layer = sprite[layerIndex];
        layer.Visible = !IsHidden(component, key);

        if (color != null)
            layer.Color = color.Value;

        if (protoId == null)
            return;

        if (sexMorph)
            protoId = HumanoidVisualLayersExtension.GetSexMorph(key, component.Sex, protoId);

        var proto = _prototypeManager.Index<HumanoidSpeciesSpriteLayer>(protoId);
        component.BaseLayers[key] = proto;
        layer.Visible &= !HasBodyReplacement(component, key);

        if (proto.MatchSkin && !overrideSkin) // Shitmed Change
            layer.Color = component.SkinColor.WithAlpha(proto.LayerAlpha);

        var spec = proto.BaseSprite;
        if (proto.FitToBody && spec is SpriteSpecifier.Rsi prosthetic)
        {
            layer.Color = color ?? Color.White;
            if (GetLimbAnatomy(component, key, nativeId) is { } anatomy)
                spec = _prosthetics.Fit(prosthetic, anatomy);
        }

        if (spec != null)
            sprite.LayerSetSprite(layerIndex, spec);
        else
            EntityManager.System<SpriteSystem>().LayerSetTexture((sprite.Owner, sprite), layerIndex,
                (Robust.Client.Graphics.Texture?) null);
    }

    private SpriteSpecifier.Rsi? GetLimbAnatomy(HumanoidAppearanceComponent humanoid, HumanoidVisualLayers layer,
        string? nativeId)
    {
        var species = _prototypeManager.Index(humanoid.Species);

        // A selected shell can define anatomy even after its marking was removed with the limb.
        if (GetLimbShell(humanoid, layer)?.Sprites.FirstOrDefault() is SpriteSpecifier.Rsi shellSprite)
            return shellSprite;

        if (humanoid.ProstheticAnatomy.TryGetValue(layer, out var shellId) &&
            _prototypeManager.TryIndex(shellId, out var removedShell) &&
            removedShell.Sprites.FirstOrDefault() is SpriteSpecifier.Rsi removedShellSprite)
            return removedShellSprite;

        if (nativeId != null &&
            _prototypeManager.TryIndex<HumanoidSpeciesSpriteLayer>(
                HumanoidVisualLayersExtension.GetSexMorph(layer, humanoid.Sex, nativeId), out var native) &&
            native.BaseSprite is SpriteSpecifier.Rsi nativeSprite)
            return nativeSprite;

        // IPCs and bodies with a missing shell marking still have anatomy in the default marking set.
        var defaults = _prototypeManager.Index<MarkingPointsPrototype>(species.MarkingPoints)
            .Points.Values.SelectMany(points => points.DefaultMarkings);
        foreach (var id in defaults)
        {
            if (_prototypeManager.TryIndex(id, out var shell) && shell.BodyPart == layer &&
                shell.Sprites.FirstOrDefault() is SpriteSpecifier.Rsi defaultShellSprite)
                return defaultShellSprite;
        }

        return null;
    }

    /// <summary>
    ///     Loads a profile directly into a humanoid.
    /// </summary>
    /// <param name="uid">The humanoid entity's UID</param>
    /// <param name="profile">The profile to load.</param>
    /// <param name="humanoid">The humanoid entity's humanoid component.</param>
    /// <remarks>
    ///     This should not be used if the entity is owned by the server. The server will otherwise
    ///     override this with the appearance data it sends over.
    /// </remarks>
    public override void LoadProfile(EntityUid uid, HumanoidCharacterProfile? profile, HumanoidAppearanceComponent? humanoid = null)
    {
        if (profile == null)
            return;

        if (!Resolve(uid, ref humanoid))
        {
            return;
        }

        var customBaseLayers = new Dictionary<HumanoidVisualLayers, CustomBaseLayerInfo>();

        var speciesPrototype = _prototypeManager.Index<SpeciesPrototype>(profile.Species);
        humanoid.GeneticallyModified = profile.TraitPreferences.Contains("GeneticModification");
        var markings = new MarkingSet(speciesPrototype.MarkingPoints, _markingManager, _prototypeManager, profile.UnrestrictedMarkings);

        // Add markings that doesn't need coloring. We store them until we add all other markings that doesn't need it.
        var markingFColored = new Dictionary<Marking, MarkingPrototype>();
        foreach (var marking in profile.Appearance.Markings)
        {
            if (_markingManager.TryGetMarking(marking, out var prototype)
                && _markingManager.CanBeApplied(profile.Species, profile.Sex, prototype, _prototypeManager, profile.UnrestrictedMarkings))
            {
                if (!prototype.ForcedColoring)
                {
                    markings.AddBack(prototype.MarkingCategory, marking);
                }
                else
                {
                    markingFColored.Add(marking, prototype);
                }
            }
        }

        // legacy: remove in the future?
        //markings.RemoveCategory(MarkingCategories.Hair);
        //markings.RemoveCategory(MarkingCategories.FacialHair);

        // We need to ensure hair before applying it or coloring can try depend on markings that can be invalid
        var hairColor = _markingManager.MustMatchSkin(profile.Species, HumanoidVisualLayers.Hair, out var hairAlpha, _prototypeManager)
            ? profile.Appearance.SkinColor.WithAlpha(hairAlpha)
            : profile.Appearance.HairColor;
        var hair = new Marking(profile.Appearance.HairStyleId,
            new[] { hairColor });

        var facialHairColor = _markingManager.MustMatchSkin(profile.Species, HumanoidVisualLayers.FacialHair, out var facialHairAlpha, _prototypeManager)
            ? profile.Appearance.SkinColor.WithAlpha(facialHairAlpha)
            : profile.Appearance.FacialHairColor;
        var facialHair = new Marking(profile.Appearance.FacialHairStyleId,
            new[] { facialHairColor });

        if (_markingManager.CanBeApplied(profile.Species, profile.Sex, hair, _prototypeManager, profile.UnrestrictedMarkings))
        {
            markings.AddBack(MarkingCategories.Hair, hair);
        }
        if (_markingManager.CanBeApplied(profile.Species, profile.Sex, facialHair, _prototypeManager, profile.UnrestrictedMarkings))
        {
            markings.AddBack(MarkingCategories.FacialHair, facialHair);
        }

        // Finally adding marking with forced colors
        foreach (var (marking, prototype) in markingFColored)
        {
            var markingColors = MarkingColoring.GetMarkingLayerColors(
                prototype,
                profile.Appearance.SkinColor,
                profile.Appearance.EyeColor,
                markings
            );
            var colored = new Marking(marking.MarkingId, markingColors) { DrawOrder = marking.DrawOrder };
            colored.CopyGlowFrom(marking, prototype.CanGlow);
            markings.AddBack(prototype.MarkingCategory, colored);
        }

        markings.EnsureSpecies(profile.Species, profile.Appearance.SkinColor, _markingManager, _prototypeManager, profile.UnrestrictedMarkings);
        markings.EnsureSexes(profile.Sex, _markingManager);
        markings.EnsureDefault(
            profile.Appearance.SkinColor,
            profile.Appearance.EyeColor,
            _markingManager);

        DebugTools.Assert(IsClientSide(uid));

        humanoid.MarkingSet = markings;
        humanoid.PermanentlyHidden = new HashSet<HumanoidVisualLayers>();
        humanoid.HiddenLayers = new Dictionary<HumanoidVisualLayers, SlotFlags>();
        humanoid.CustomBaseLayers = customBaseLayers;
        humanoid.ProstheticAnatomy.Clear();
        humanoid.Sex = profile.Sex;
        humanoid.Gender = profile.Gender;
        humanoid.Age = profile.Age;
        humanoid.Species = profile.Species;
        humanoid.ApplyAriralSprites(profile.Appearance);
        humanoid.SkinColor = profile.Appearance.SkinColor;
        humanoid.EyeColor = profile.Appearance.EyeColor;
        humanoid.Tattoos = Content.Shared._DeepLagoon.Tattoos.Tattoo.Sanitize(profile.Appearance.Tattoos);
        humanoid.BodyFeatures = Content.Shared._DeepLagoon.BodyCustomization.BodyCustomizationCatalog.Sanitize(profile.Appearance.BodyFeatures);
        humanoid.PlantigradeLegs = profile.Appearance.PlantigradeLegs && speciesPrototype.PlantigradeSprites != null;
        humanoid.Height = profile.Appearance.Height;
        humanoid.Width = profile.Appearance.Width;

        // Apply scaling for client-side preview (width, height)
        var sprite = Comp<SpriteComponent>(uid);
        // Check to prevent sprite scale errors for old profiles
        var width = profile.Appearance.Width <= 0.005f ? 1.0f : profile.Appearance.Width;
        var height = profile.Appearance.Height <= 0.005f ? 1.0f : profile.Appearance.Height;
        var scale = new Vector2(width, height);
        // Default runtime profiles retain the playable mob's authored scale. Dummies
        // can have a different base scale, so use the species prototype for previews.
        if (scale == Vector2.One &&
            _prototypeManager.Index(speciesPrototype.Prototype).TryGetComponent<SpriteComponent>(out var nativeSprite))
            scale = nativeSprite.Scale;
        sprite.Scale = scale;

        UpdateSprite(humanoid, Comp<SpriteComponent>(uid));
    }

    private void ApplyMarkingSet(HumanoidAppearanceComponent humanoid, SpriteComponent sprite)
    {
        // I am lazy and I CBF resolving the previous mess, so I'm just going to nuke the markings.
        // Really, markings should probably be a separate component altogether.
        ClearAllMarkings(humanoid, sprite);

        foreach (var marking in humanoid.MarkingSet.Markings.Values.SelectMany(list => list)
                     .OrderByDescending(marking => marking.DrawOrder)
                     .ThenByDescending(marking => _markingManager.TryGetMarking(marking, out var prototype)
                         && sprite.LayerMapTryGet(prototype.BodyPart, out var layer) ? layer : -1))
        {
            if (_markingManager.TryGetMarking(marking, out var markingPrototype))
                ApplyMarking(markingPrototype, marking, humanoid, sprite);
        }

        humanoid.ClientOldMarkings = new MarkingSet(humanoid.MarkingSet);
    }

    private void ClearAllMarkings(HumanoidAppearanceComponent humanoid, SpriteComponent sprite)
    {
        foreach (var markingList in humanoid.ClientOldMarkings.Markings.Values)
        {
            foreach (var marking in markingList)
            {
                RemoveMarking(marking, sprite);
            }
        }

        humanoid.ClientOldMarkings.Clear();

        foreach (var markingList in humanoid.MarkingSet.Markings.Values)
        {
            foreach (var marking in markingList)
            {
                RemoveMarking(marking, sprite);
            }
        }
    }

    private void RemoveMarking(Marking marking, SpriteComponent spriteComp)
    {
        if (!_markingManager.TryGetMarking(marking, out var prototype))
        {
            return;
        }

        foreach (var sprite in prototype.Sprites)
        {
            if (sprite is not SpriteSpecifier.Rsi rsi)
            {
                continue;
            }

            var layerId = $"{marking.MarkingId}-{rsi.RsiState}";
            if (!spriteComp.LayerMapTryGet(layerId, out var index))
            {
                continue;
            }

            spriteComp.LayerMapRemove(layerId);
            spriteComp.RemoveLayer(index);
        }
    }
    private void ApplyMarking(MarkingPrototype markingPrototype,
        Marking marking,
        HumanoidAppearanceComponent humanoid,
        SpriteComponent sprite)
    {
        var colors = marking.MarkingColors;
        var visible = marking.Visible;
        var species = _prototypeManager.Index(humanoid.Species);
        var markingAnchor = markingPrototype.GetLayerAnchor(species);
        if (!sprite.LayerMapTryGet(markingAnchor, out int targetLayer))
        {
            if (!humanoid.UnrestrictedMarkings) return;
            targetLayer = sprite.LayerMapReserveBlank(markingAnchor);
        }

        visible &= !IsHidden(humanoid, markingPrototype.BodyPart);
        var setting = humanoid.BaseLayers.GetValueOrDefault(markingPrototype.BodyPart);
        visible &= humanoid.UnrestrictedMarkings || setting?.AllowsMarkings == true;
        if (setting?.FitToBody == true)
        {
            var defaults = _prototypeManager.Index<MarkingPointsPrototype>(species.MarkingPoints).Points.Values;
            visible &= !markingPrototype.IsBodyReplacement && !defaults.Any(points => points.DefaultMarkings.Contains(markingPrototype.ID));
        }

        for (var j = 0; j < markingPrototype.Sprites.Count; j++)
        {
            var markingSprite = markingPrototype.Sprites[j];

            if (markingSprite is not SpriteSpecifier.Rsi rsi)
            {
                continue;
            }

            var layerId = $"{markingPrototype.ID}-{rsi.RsiState}";

            var selectedSprite = rsi;
            if (humanoid.PlantigradeLegs && markingPrototype.BodyPart is
                HumanoidVisualLayers.LLeg or HumanoidVisualLayers.RLeg or HumanoidVisualLayers.LFoot or HumanoidVisualLayers.RFoot &&
                _prototypeManager.Index(humanoid.Species).PlantigradeMarkings is { } legMarkings &&
                _resources.GetResource<RSIResource>(new ResPath("/Textures") / legMarkings).RSI.TryGetState(rsi.RsiState, out _))
                selectedSprite = new SpriteSpecifier.Rsi(legMarkings, rsi.RsiState);

            if (!sprite.LayerMapTryGet(layerId, out _))
            {
                var insertionLayer = targetLayer + j + 1;
                if (markingPrototype.SpriteLayers.TryGetValue(rsi.RsiState, out var anchor)
                    && sprite.LayerMapTryGet(anchor, out var anchorLayer))
                    insertionLayer = anchorLayer + 1;
                if (markingPrototype.SpriteLayersBefore.TryGetValue(rsi.RsiState, out var before)
                    && sprite.LayerMapTryGet(before, out var beforeLayer))
                    insertionLayer = beforeLayer;
                // Render reptilian tails behind the legs.
                if (species.ID == "Reptilian" &&
                    markingPrototype.BodyPart == HumanoidVisualLayers.Tail &&
                    sprite.LayerMapTryGet(HumanoidVisualLayers.RLeg, out var legLayer))
                {
                    insertionLayer = legLayer;
                }

                // Keep the front tail layer above legs and feet.
                if (markingPrototype.BodyPart == HumanoidVisualLayers.Tail &&
                    !markingPrototype.SpriteLayersBefore.ContainsKey(rsi.RsiState))
                {
                    if (sprite.LayerMapTryGet(HumanoidVisualLayers.LFoot, out var leftFoot))
                        insertionLayer = Math.Max(insertionLayer, leftFoot + 1);

                    if (sprite.LayerMapTryGet(HumanoidVisualLayers.RFoot, out var rightFoot))
                        insertionLayer = Math.Max(insertionLayer, rightFoot + 1);
                }
                var layer = sprite.AddLayer(markingSprite, insertionLayer);
                sprite.LayerMapSet(layerId, layer);
                sprite.LayerSetSprite(layerId, selectedSprite);
            }
            if (marking.IsUnshaded(j) && markingPrototype.CanGlow)
                sprite.LayerSetShader(layerId, "unshaded");
            else if (markingPrototype.Shader is { } shader) sprite.LayerSetShader(layerId, shader);
            else sprite.LayerSetShader(layerId, null, null);
            sprite.LayerSetVisible(layerId, visible);

            if (!visible)
            {
                continue;
            }

            // Okay so if the marking prototype is modified but we load old marking data this may no longer be valid
            // and we need to check the index is correct.
            // So if that happens just default to white?
            if (colors != null && j < colors.Count)
            {
                sprite.LayerSetColor(layerId, colors[j]);
            }
            else if (colors is { Count: > 0 } && markingPrototype.SpriteLayers.Count > 0)
            {
                sprite.LayerSetColor(layerId, colors[0]);
            }
            else
            {
                sprite.LayerSetColor(layerId, Color.White);
            }
        }
    }

    public override void SetSkinColor(EntityUid uid, Color skinColor, bool sync = true, bool verify = true, HumanoidAppearanceComponent? humanoid = null)
    {
        if (!Resolve(uid, ref humanoid) || humanoid.SkinColor == skinColor)
            return;

        base.SetSkinColor(uid, skinColor, false, verify, humanoid);

        if (!TryComp(uid, out SpriteComponent? sprite))
            return;

        foreach (var (layer, spriteInfo) in humanoid.BaseLayers)
        {
            if (!spriteInfo.MatchSkin)
                continue;

            var index = sprite.LayerMapReserveBlank(layer);
            sprite[index].Color = skinColor.WithAlpha(spriteInfo.LayerAlpha);
        }
        EntityManager.System<Content.Client._DeepLagoon.BodyCustomization.BodyCustomizationVisualizerSystem>().Refresh(uid, humanoid, sprite);
        EntityManager.System<Content.Client._DeepLagoon.Tattoos.TattooVisualizerSystem>().Refresh(uid, humanoid, sprite);
    }

    public override void SetLayerVisibility(
        Entity<HumanoidAppearanceComponent> ent,
        HumanoidVisualLayers layer,
        bool visible,
        SlotFlags? slot,
        ref bool dirty)
    {
        base.SetLayerVisibility(ent, layer, visible, slot, ref dirty);

        var sprite = Comp<SpriteComponent>(ent);
        if (!sprite.LayerMapTryGet(layer, out var index))
        {
            if (!visible)
                return;
            index = sprite.LayerMapReserveBlank(layer);
        }

        var spriteLayer = sprite[index];
        spriteLayer.Visible = visible && !HasBodyReplacement(ent.Comp, layer);
        EntityManager.System<Content.Client._DeepLagoon.Tattoos.TattooVisualizerSystem>().UpdateVisibility(ent.Owner, ent.Comp, sprite);
        EntityManager.System<Content.Client._DeepLagoon.BodyCustomization.BodyCustomizationVisualizerSystem>().UpdateVisibility(ent.Owner, ent.Comp, sprite);

        // I fucking hate this. I'll get around to refactoring sprite layers eventually I swear
        // Just a week away...

        foreach (var markingList in ent.Comp.MarkingSet.Markings.Values)
        {
            foreach (var marking in markingList)
            {
                if (_markingManager.TryGetMarking(marking, out var markingPrototype) && markingPrototype.BodyPart == layer)
                    ApplyMarking(markingPrototype, marking, ent, sprite);
            }
        }
        if (layer == HumanoidVisualLayers.Hair)
            EntityManager.System<Content.Client._DeepLagoon.BodyCustomization.ClothingBodyFitSystem>()
                .RefreshHair(ent.Owner, ent.Comp, sprite);
    }

    private bool HasBodyReplacement(HumanoidAppearanceComponent humanoid, HumanoidVisualLayers layer) =>
        humanoid.BaseLayers.GetValueOrDefault(layer)?.FitToBody != true &&
        humanoid.MarkingSet.Markings.Values.SelectMany(markings => markings).Any(marking => marking.Visible
            && _markingManager.TryGetMarking(marking, out var prototype) && prototype.IsBodyReplacement && prototype.BodyPart == layer
            && (humanoid.UnrestrictedMarkings || humanoid.BaseLayers.TryGetValue(layer, out var setting) && setting.AllowsMarkings));
}
