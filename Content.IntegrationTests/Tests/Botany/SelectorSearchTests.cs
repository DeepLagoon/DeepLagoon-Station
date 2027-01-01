using Content.Client.Botany.UI;
using Content.Shared.Botany;
using Robust.Shared.Localization;
using System.Globalization;
using Content.Shared.Botany.Selector.Effects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class SelectorSearchTests
{
    [Test]
    public async Task IdleGenomeFramesReuseLabelLayoutAndViewChangesInvalidateIt()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            using var map = new Content.Client.Botany.UI.SelectorGenomeMapControl();
            var size = new System.Numerics.Vector2(500, 500);
            map.Measure(size);
            map.Arrange(Robust.Shared.Maths.UIBox2.FromDimensions(System.Numerics.Vector2.Zero, size));
            var nodes = new Content.Client.Botany.UI.SelectorMapNode[]
            {
                new("root", Content.Client.Botany.UI.SelectorMapNodeKind.Root, new(0, 0), "Root"),
                new("left", Content.Client.Botany.UI.SelectorMapNodeKind.Major, new(-80, 20), "Yield"),
                new("right", Content.Client.Botany.UI.SelectorMapNodeKind.Keystone, new(90, 30), "Water"),
            };
            var edges = new Content.Client.Botany.UI.SelectorMapEdge[] { new("root", "left"), new("root", "right") };
            map.SetMap(nodes, edges);
            var ensure = map.GetType().GetMethod("EnsureLabelLayout",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            bool Rebuilt() => (bool) ensure.Invoke(map, null)!;
            Assert.That(Rebuilt(), Is.True);
            for (var i = 0; i < 60; i++)
                Assert.That(Rebuilt(), Is.False, "An idle frame must not repeat the label collision search.");
            map.SetSearch("water");
            Assert.That(Rebuilt(), Is.True);
            map.SetSelection(["root"], ["left"], [edges[0]]);
            Assert.That(Rebuilt(), Is.True);
            map.Arrange(Robust.Shared.Maths.UIBox2.FromDimensions(System.Numerics.Vector2.Zero, size / 1.2f));
            Assert.That(Rebuilt(), Is.True);
            map.SetMap(nodes, edges);
            Assert.That(Rebuilt(), Is.True);
            Assert.That(Rebuilt(), Is.False);
        });
        await pair.CleanReturnAsync();
    }


    [TestCase("ПОТЕНЦИЯ", "Потенция", "+5 потенции", "", true)]
    [TestCase("урожайность", "Концентрация", "Урожайность: −50%|Вещества: +100%", "", true)]
    [TestCase("+50%", "Выход", "Урожайность: + 50 %", "", true)]
    [TestCase("-50%", "Концентрация", "Урожайность: −50%", "", true)]
    [TestCase("потенция", "Селекция", "+5 потенции", "Потенция", true)]
    [TestCase("семена", "Извлечение", "", "Семёна", true)]
    [TestCase("   ", "Созревание", "+1 цикл", "", true)]
    [TestCase("яд", "Созревание", "+1 цикл", "", false)]
    [TestCase("+50%", "Концентрация", "Урожайность: −50%", "", false)]
    [TestCase("yield", "Урожайность", "+1 плод", "", false)]
    public void SearchesDisplayText(string query, string title, string description, string aliases, bool expected) =>
        Assert.That(SelectorGenomeSearch.Matches(query, title, description, aliases), Is.EqualTo(expected));

    [Test]
    public async Task EveryCatalogEffectLocalizesAndIsSearchableThroughWire()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var loc = pair.Client.ResolveDependency<ILocalizationManager>();
            var original = loc.DefaultCulture;
            try
            {
                SelectorNodeText Resolve(EffectDefinition effect) => SelectorNodeText.FromWire(new SelectorNodeWire(
                    effect.Id, (SelectorWireKind)effect.Kind, 0, 0, 0, 0, effect.Id, null,
                    effect.NameLocId, true, effect.DescriptionLocId, true));

                foreach (var (culture, search, name) in new[] { ("en-US", "yield", "Concentration"),
                             ("ru-RU", "урожайность", "Концентрация") })
                {
                    loc.SetCulture(CultureInfo.GetCultureInfo(culture));
                    foreach (var effect in EffectCatalog.All)
                    {
                        Assert.That(loc.TryGetString(effect.NameLocId, out _), Is.True, effect.Id);
                        Assert.That(loc.TryGetString(effect.DescriptionLocId, out _), Is.True, effect.Id);
                        var localized = Resolve(effect);
                        Assert.That(localized.Name, Is.Not.Empty.And.Not.EqualTo(effect.NameLocId));
                        Assert.That(localized.Description, Is.Not.Empty.And.Not.EqualTo(effect.DescriptionLocId));
                        Assert.That(SelectorGenomeSearch.Matches(localized.Name, localized.Name, localized.Description), Is.True);
                    }
                    var concentration = Resolve(EffectCatalog.ById["concentration"]);
                    Assert.That(concentration.Name, Is.EqualTo(name));
                    Assert.That(SelectorGenomeSearch.Matches(search, concentration.Name, concentration.Description), Is.True);
                    Assert.That(SelectorGenomeSearch.Matches("+100%", concentration.Name, concentration.Description), Is.True);
                }
            }
            finally
            {
                loc.DefaultCulture = original!;
            }
        });
        await pair.CleanReturnAsync();
    }
}
