using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Content.Client.Clothing;
using Content.Client.Inventory;
using Content.Client._DeepLagoon.BodyCustomization;
using Content.Client._DeepLagoon.Tattoos;
using Content.Shared._DeepLagoon.BodyCustomization;
using Content.Shared._DeepLagoon.Tattoos;
using Content.Shared.Humanoid;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Content.Shared.Station;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class TattooClothingTests
{
    private static Dictionary<(HumanoidVisualLayers, int), OwnedTexture> Masks(TattooVisualizerSystem system, EntityUid uid)
    {
        var owners = (IDictionary)typeof(TattooVisualizerSystem).GetField("_visuals", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(system)!;
        var visuals = owners[uid]!;
        return (Dictionary<(HumanoidVisualLayers, int), OwnedTexture>)visuals.GetType().GetField("Masks")!.GetValue(visuals)!;
    }

    private static int SkinTextureCount(TattooVisualizerSystem system, EntityUid uid)
    {
        var owners = (IDictionary)typeof(TattooVisualizerSystem).GetField("_visuals", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(system)!;
        var visuals = owners[uid]!;
        return ((ICollection)visuals.GetType().GetField("Textures")!.GetValue(visuals)!).Count;
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClothesCoverBothInkChannelsAndUnequippingRevealsSkin(bool replicated)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
            { Destructive = true, Connected = replicated, InLobby = !replicated });
        var map = await pair.CreateTestMap();
        EntityUid serverBody = default, body = default;
        var gear = new StartingGearPrototype { Equipment = new()
        {
            ["jumpsuit"] = "ClothingUniformJumpsuitColorBlack", ["outerClothing"] = "ClothingOuterCoatLab",
            ["head"] = "ClothingHeadHatBeretCmo", ["gloves"] = "ClothingHandsGlovesNitrile", ["shoes"] = "ClothingShoesBootsJack",
        } };
        if (replicated)
        {
            await pair.Server.WaitAssertion(() =>
            {
                var e = pair.Server.EntMan;
                serverBody = e.SpawnEntity("MobHumanDummy", map.GridCoords);
                e.System<SharedStationSpawningSystem>().EquipStartingGear(serverBody, gear);
                pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), serverBody);
            });
            await pair.RunTicksSync(10);
            await pair.Client.WaitAssertion(() => body = pair.Client.PlayerMan.LocalEntity!.Value);
        }
        else await pair.Client.WaitAssertion(() => body = pair.Client.EntMan.SpawnEntity("MobHumanDummy", MapCoordinates.Nullspace));

        foreach (var mode in new[] { 0, 1, 2, 3 })
        foreach (var direction in Enumerable.Range(0, 4))
        {
            var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human");
            foreach (var part in new[] { HumanoidVisualLayers.Chest, HumanoidVisualLayers.Head, HumanoidVisualLayers.LArm,
                         HumanoidVisualLayers.LLeg, HumanoidVisualLayers.LHand, HumanoidVisualLayers.LFoot })
                profile.Appearance.Tattoos.Add(new Tattoo { BodyPart = part, Direction = direction,
                    NormalBitmap = Content.Tests._DeepLagoon.TattooTests.Bitmap(), GlowBitmap = Content.Tests._DeepLagoon.TattooTests.Bitmap(true) });
            if (mode > 0)
            {
                var belly = BodyCustomizationCatalog.Default("belly");
                belly.Enabled = true; belly.Size = "2"; belly.Visibility = mode == 1 ? 1 : 2;
                belly.ShowThroughClothing = mode != 3;
                profile.Appearance.BodyFeatures.Add(belly);
            }
            if (replicated)
            {
                await pair.Server.WaitAssertion(() =>
                {
                    var e = pair.Server.EntMan;
                    e.System<SharedHumanoidAppearanceSystem>().LoadProfile(serverBody, profile);
                    e.Dirty(serverBody, e.GetComponent<HumanoidAppearanceComponent>(serverBody));
                });
                await pair.RunTicksSync(10);
            }
            else await pair.Client.WaitAssertion(() =>
            {
                var e = pair.Client.EntMan;
                e.System<Content.Client.Humanoid.HumanoidAppearanceSystem>().LoadProfile(body, profile);
                if (mode == 0 && direction == 0) e.System<SharedStationSpawningSystem>().EquipStartingGear(body, gear);
                e.System<ClientClothingSystem>().RefreshLegShape(body);
            });
            await pair.Client.WaitAssertion(() =>
            {
                var e = pair.Client.EntMan;
                var sprite = e.GetComponent<SpriteComponent>(body);
                var humanoid = e.GetComponent<HumanoidAppearanceComponent>(body);
                var tattoos = e.System<TattooVisualizerSystem>();
                var fitting = e.System<ClothingBodyFitSystem>();
                var anatomy = e.System<BodyCustomizationVisualizerSystem>();
                var prototypes = pair.Client.ProtoMan;
                tattoos.Refresh(body, humanoid, sprite);
                Assert.That(SkinTextureCount(tattoos, body), Is.EqualTo(mode == 2 ? 14 : 12),
                    "Hidden anatomy must not extend tattoo ink outside the visible skin contour.");
                var clothes = TattooClothingCoverage.Layers(sprite, e.GetComponent<InventorySlotsComponent>(body));
                Assert.That(clothes.Count, Is.GreaterThanOrEqualTo(5), "Test actual equipped layers, not empty slot bookmarks.");
                var frames = new Dictionary<(RSI.State, int, int), Image<Rgba32>>();
                Image<Rgba32> Read(RSI.State state, int dir, int frame)
                {
                    var key = (state, dir, frame);
                    if (!frames.TryGetValue(key, out var image)) frames.Add(key, image = TattooSpriteFrames.Read(state, dir, frame));
                    return image;
                }
                try
                {
                    var covered = 0; var exposed = 0;
                    foreach (var tattoo in humanoid.Tattoos)
                    {
                        Assert.That(TattooBodyPreview.TrySource(humanoid, sprite, prototypes, tattoo.BodyPart, out var skin), Is.True);
                        var normal = sprite.LayerMapGet($"dl-tattoo/{tattoo.Id}/False");
                        var glow = sprite.LayerMapGet($"dl-tattoo/{tattoo.Id}/True");
                        Assert.That(sprite[normal].Visible && sprite[glow].Visible, Is.True);
                        var crossed = clothes.Where(g => g.Index < normal).ToList();
                        Assert.That(Masks(tattoos, body).ContainsKey((tattoo.BodyPart, direction)), Is.EqualTo(crossed.Count > 0),
                            $"{tattoo.BodyPart}, anatomy mode {mode}: ink above a garment needs its opacity mask.");
                        Assert.That(clothes.Any(g => g.Index > normal && g.Index < glow), Is.False,
                            "Ordinary and luminous ink must have identical clothing coverage.");
                        Assert.That(normal, Is.GreaterThan(skin), "Exposed skin must not draw over its own ink after anatomy moves it.");
                        using var coverage = TattooClothingCoverage.Read(body, sprite, skin, int.MaxValue, direction, clothes, fitting, Read);
                        using var crossedMask = TattooClothingCoverage.Read(body, sprite, skin, normal, direction, clothes, fitting, Read);
                        if (mode >= 2 && tattoo.BodyPart == HumanoidVisualLayers.Chest)
                            Assert.That(crossedMask.GetPixelSpan().ToArray().Any(pixel => pixel.A > 0), Is.True,
                                "Above-clothing anatomy still needs a nonempty clothing mask on both ink channels.");
                        using var surface = TattooBodyPreview.ReadSkin(sprite, skin, direction,
                            anatomy.LayerIndices(body, sprite, tattoo.BodyPart).Where(i => sprite[i].Visible));
                        for (var y = 0; y < surface.Height; y++)
                        for (var x = 0; x < surface.Width; x++)
                        {
                            if (surface[x, y].A == 0) continue;
                            if (coverage[x, y].A == 255) covered++;
                            if (coverage[x, y].A == 0) exposed++;
                            if (crossed.Count == clothes.Count)
                                Assert.That(crossedMask[x, y].A, Is.EqualTo(coverage[x, y].A));
                        }
                    }
                    Assert.That(covered, Is.GreaterThan(0), "The outfit must cover tattooable skin.");
                    Assert.That(exposed, Is.GreaterThan(0), "Open skin must remain tattooable with this outfit.");
                    var cached = Masks(tattoos, body).ToArray();
                    tattoos.Refresh(body, humanoid, sprite);
                    Assert.That(Masks(tattoos, body).ToArray(), Is.EqualTo(cached), "Unchanged outfits must reuse their mask textures.");
                }
                finally { foreach (var frame in frames.Values) frame.Dispose(); }
            });
        }
        if (replicated)
        {
            await pair.Server.WaitAssertion(() =>
            {
                foreach (var slot in gear.Equipment.Keys)
                    Assert.That(pair.Server.EntMan.System<InventorySystem>().TryUnequip(serverBody, slot, force: true), Is.True);
            });
            await pair.RunTicksSync(10);
        }
        else await pair.Client.WaitAssertion(() =>
        {
            foreach (var slot in gear.Equipment.Keys)
                Assert.That(pair.Client.EntMan.System<InventorySystem>().TryUnequip(body, slot, force: true, reparent: false), Is.True);
        });
        await pair.Client.WaitAssertion(() =>
        {
            var e = pair.Client.EntMan;
            var tattoos = e.System<TattooVisualizerSystem>();
            tattoos.FrameUpdate(0);
            Assert.That(Masks(tattoos, body), Is.Empty, "Removing clothes must remove their masks without editing the tattoo.");
            Assert.That(SkinTextureCount(tattoos, body), Is.EqualTo(14), "Undressing must restore ink on newly exposed anatomy.");
            var sprite = e.GetComponent<SpriteComponent>(body);
            foreach (var tattoo in e.GetComponent<HumanoidAppearanceComponent>(body).Tattoos)
            foreach (var glow in new[] { false, true })
                Assert.That(sprite[sprite.LayerMapGet($"dl-tattoo/{tattoo.Id}/{glow}")].Visible, Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CoveragePreservesCutoutsOpacityAndLayerOrder()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var e = pair.Client.EntMan;
            var uid = e.SpawnEntity("MobHumanDummy", MapCoordinates.Nullspace);
            try
            {
                var sprite = e.GetComponent<SpriteComponent>(uid);
                var skin = sprite.LayerMapGet(HumanoidVisualLayers.Chest);
                var layer = new SpriteComponent.Layer((SpriteComponent.Layer)sprite[skin], sprite) { Color = Color.White };
                var size = layer.ActualState!.Size;
                using var fabric = new Image<Rgba32>(size.X, size.Y);
                for (var y = 0; y < size.Y / 2; y++)
                for (var x = 0; x < size.X; x++) fabric[x, y] = new Rgba32(255, 255, 255, 255);
                var garments = new List<TattooClothingCoverage.Garment> { new("test-fabric", skin + 1, layer) };
                var fitting = e.System<ClothingBodyFitSystem>();
                Image<Rgba32> Read(RSI.State _, int __, int ___) => fabric;
                using var opaque = TattooClothingCoverage.Read(uid, sprite, skin, skin + 2, 0, garments, fitting, Read);
                Assert.That(opaque[2, 2].A, Is.EqualTo(255));
                Assert.That(opaque[2, size.Y - 3].A, Is.Zero, "A transparent opening must not hide ink.");
                layer.Color = Color.White.WithAlpha(.5f);
                using var sheer = TattooClothingCoverage.Read(uid, sprite, skin, skin + 2, 0, garments, fitting, Read);
                Assert.That(sheer[2, 2].A, Is.InRange(127, 128));
                using var above = TattooClothingCoverage.Read(uid, sprite, skin, skin + 1, 0, garments, fitting, Read);
                Assert.That(above.GetPixelSpan().ToArray().All(pixel => pixel.A == 0), Is.True,
                    "Garments above the ink cover it naturally and must not attenuate it twice.");
                layer.Offset += new System.Numerics.Vector2(2, 0);
                using var shifted = TattooClothingCoverage.Read(uid, sprite, skin, skin + 2, 0, garments, fitting, Read);
                Assert.That(shifted.GetPixelSpan().ToArray().All(pixel => pixel.A == 0), Is.True,
                    "An offset garment must not conceal unrelated skin pixels.");

                var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human");
                var tattoo = new Tattoo { NormalBitmap = Content.Tests._DeepLagoon.TattooTests.Bitmap(),
                    GlowBitmap = Content.Tests._DeepLagoon.TattooTests.Bitmap(true) };
                profile.Appearance.Tattoos.Add(tattoo);
                var belly = BodyCustomizationCatalog.Default("belly");
                belly.Enabled = true; belly.Size = "2"; belly.Visibility = 2;
                profile.Appearance.BodyFeatures.Add(belly);
                e.System<SharedStationSpawningSystem>().EquipStartingGear(uid,
                    new StartingGearPrototype { Equipment = new() { ["jumpsuit"] = "ClothingUniformJumpsuitColorBlack" } });
                e.System<Content.Client.Humanoid.HumanoidAppearanceSystem>().LoadProfile(uid, profile);
                e.System<ClientClothingSystem>().RefreshLegShape(uid);
                var sprites = e.System<SpriteSystem>();
                sprites.LayerSetRsi((uid, sprite), "jumpsuit-0",
                    new ResPath("/Textures/Clothing/Uniforms/Jumpsuit/lawyergalaxyred.rsi"), "equipped-INNERCLOTHING");
                sprites.LayerSetAnimationTime((uid, sprite), "jumpsuit-0", 0);
                var tattoos = e.System<TattooVisualizerSystem>();
                tattoos.Refresh(uid, e.GetComponent<HumanoidAppearanceComponent>(uid), sprite);
                var original = Masks(tattoos, uid)[(HumanoidVisualLayers.Chest, 0)];
                var garment = (SpriteComponent.Layer)sprite[sprite.LayerMapGet("jumpsuit-0")];
                Assert.That(garment.ActualState!.DelayCount, Is.GreaterThan(1));
                sprites.LayerSetAnimationTime((uid, sprite), "jumpsuit-0", .09f);
                Assert.That(garment.AnimationFrame, Is.GreaterThan(0));
                tattoos.FrameUpdate(0);
                var animated = Masks(tattoos, uid)[(HumanoidVisualLayers.Chest, 0)];
                Assert.That(animated, Is.Not.SameAs(original), "A new clothing frame must refresh coverage without an equipment event.");
                tattoos.FrameUpdate(0);
                Assert.That(Masks(tattoos, uid)[(HumanoidVisualLayers.Chest, 0)], Is.SameAs(animated),
                    "Repeated render frames must reuse the texture while the clothing frame is unchanged.");
            }
            finally { e.DeleteEntity(uid); }
        });
        await pair.CleanReturnAsync();
    }
}
