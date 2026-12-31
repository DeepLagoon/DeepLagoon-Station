using System.Linq;
using System.Text.Json;
using Content.Client._DeepLagoon.Tattoos;
using Content.Client._Mono.Company;
using Content.Client.Lobby;
using Content.Client.Lobby.UI;
using Content.Client.Players.PlayTimeTracking;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Log;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class XenomorphMarkingTests
{
    private const string Legacy = "BlueMoonMam_body_markings";
    private const string Drone = Legacy + "XenoHead";
    private const string Warrior = Legacy + "TertiaryXenoHead";

    [Test]
    public async Task XenoOverlaysKeepSavedColorsAndRespectEditorFilters()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var prototypes = client.ResolveDependency<IPrototypeManager>();
            var manager = client.ResolveDependency<MarkingManager>();
            var resources = client.ResolveDependency<IResourceCache>();
            using var editor = new HumanoidProfileEditor(client.ResolveDependency<IClientPreferencesManager>(),
                client.ResolveDependency<IConfigurationManager>(), client.EntMan, client.ResolveDependency<IFileDialogManager>(),
                client.ResolveDependency<ILogManager>(), client.ResolveDependency<IPlayerManager>(), prototypes,
                resources, client.ResolveDependency<JobRequirementsManager>(),
                manager, client.ResolveDependency<CompanyManager>());
            var human = HumanoidCharacterProfile.DefaultWithSpecies("Human").WithSex(Sex.Male);
            editor.SetProfile(human, 0);
            Assert.That(Add(Drone), Is.False);
            var modified = human.WithTraitPreference("GeneticModification", prototypes);
            editor.SetProfile(modified, 0);
            Assert.That(Add(Legacy + "XenoChestFemale"), Is.False);
            Assert.That(Add("XenomorphTailAltAnimated"), Is.False);
            Assert.That(Add(Drone), Is.True);
            Assert.That(editor.HandleTguiProfileAction("marking-combine", "{\"value\":\"Head\"}"), Is.True);
            Assert.That(Add(Warrior), Is.True);
            Assert.That(Add(Legacy + "XenoChestMale"), Is.True);
            Assert.That(Add(Legacy + "XenoLArm"), Is.True);
            Assert.That(Add("XenomorphDigitigradeLLeg"), Is.True);
            Assert.That(Add("XenomorphQueenBackplate"), Is.True);
            Assert.That(Add("XenomorphTailAlt"), Is.True);
            var selected = editor.Profile!.Appearance.Markings.Select(m => m.MarkingId);
            Assert.That(selected, Is.SupersetOf(new[] { Drone, Warrior, Legacy + "XenoChestMale",
                Legacy + "XenoLArm", Legacy + "XenoRArm", "XenomorphDigitigradeLLeg", "XenomorphDigitigradeRLeg",
                "XenomorphQueenBackplate", "XenomorphTailAlt" }));

            var dummy = editor.PreviewDummy;
            var sprite = client.EntMan.GetComponent<SpriteComponent>(dummy);
            var sprites = client.EntMan.System<SpriteSystem>();
            Assert.That(sprite[sprites.LayerMapGet((dummy, sprite), Drone + "-xeno_drone-head")].Visible, Is.True);
            Assert.That(sprite[sprites.LayerMapGet((dummy, sprite), Warrior + "-xeno_warrior-head")].Visible, Is.True);
            Assert.That(sprite[sprites.LayerMapGet((dummy, sprite), HumanoidVisualLayers.Head)].Visible, Is.True);

            var overlays = manager.Markings.Values.Where(p => p.Sprites.OfType<SpriteSpecifier.Rsi>()
                .Any(s => s.RsiPath.ToString() == "_DeepLagoon/Customization/xeno.rsi")).ToArray();
            Assert.That(overlays, Has.Length.EqualTo(19));
            foreach (var part in overlays)
            {
                var id = part.ID;
                var sex = part.SexRestriction ?? Sex.Male;
                Assert.That(manager.CanBeApplied("Human", sex, part, prototypes), Is.False, id);
                Assert.That(manager.CanBeApplied("Synth", sex, part, prototypes), Is.True, id);
                Assert.That(part.EditorHidden, Is.EqualTo(id == "XenomorphTailAltAnimated"), id);
                Assert.That(part.CanGlow && !part.ForcedColoring, Is.True, id);
                var layer = (SpriteSpecifier.Rsi) part.Sprites.Single();
                var rsi = resources.GetResource<RSIResource>(new ResPath("/Textures") / layer.RsiPath).RSI;
                Assert.That(rsi.TryGetState(layer.RsiState, out var state), Is.True, id);
                Assert.That(state!.RsiDirections, Is.EqualTo(RsiDirectionType.Dir4), id);
                Assert.That(state.IsAnimated, Is.EqualTo(id == "XenomorphTailAltAnimated"), id);
                for (var direction = 0; direction < 4; direction++)
                for (var frame = 0; frame < state.DelayCount; frame++)
                {
                    using var image = TattooSpriteFrames.Read(state, direction, frame);
                    var visible = 0;
                    for (var y = 0; y < image.Height; y++)
                    for (var x = 0; x < image.Width; x++)
                        if (image[x, y].A != 0)
                            visible++;
                    // The old frontal palette fragments were only 2–5 pixels. A far arm is occluded in profile.
                    Assert.That(visible, Is.GreaterThan(direction < 2 ? 16 : 0), $"{id}/{direction}/{frame}");
                }

                var saved = Marking.ParseFromDbString($"{id}@#376A8BFF@3@1")!;
                var valid = HumanoidCharacterAppearance.EnsureValid(modified.Appearance.WithMarkings(new() { saved }),
                    "Human", sex, modified.UnrestrictedMarkings);
                var restored = valid.Markings.Single(m => m.MarkingId == id);
                Assert.That(restored.MarkingColors.Single(), Is.EqualTo(Color.FromHex("#376A8B")), id);
                Assert.That(restored.IsUnshaded(0), Is.True, id);
            }

            bool Add(string id) => editor.HandleTguiProfileAction("marking-add", JsonSerializer.Serialize(new { value = id }));
        });
        await pair.CleanReturnAsync();
    }
}
