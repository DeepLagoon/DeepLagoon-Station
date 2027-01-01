using System.Collections.Generic;
using System.Linq;
using Content.Client.Guidebook;
using Content.Client.Guidebook.Controls;
using Content.Client.Guidebook.Richtext;
using Content.Shared.Guidebook;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.ContentPack;

namespace Content.IntegrationTests.Tests.Guidebook;

[TestFixture]
public sealed class KitchenGuidebookOnboardingTests
{
    [TestCase("Chef")]
    [TestCase("FoodRecipes")]
    public async Task StarterKitchenPagesRenderAndExposeActualRecipeCards(string page)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        await client.WaitIdleAsync();
        var proto = client.ResolveDependency<IPrototypeManager>();
        var resource = client.ResolveDependency<IResourceManager>();
        var parser = client.ResolveDependency<DocumentParsingManager>();
        await client.WaitAssertion(() =>
        {
            using var reader = resource.ContentFileReadText(proto.Index<GuideEntryPrototype>(page).Text);
            using var doc = new Document();
            Assert.That(parser.TryAddMarkup(doc, reader.ReadToEnd()), Is.True);
            static IEnumerable<Control> Descendants(Control root)
            {
                foreach (var child in root.Children)
                {
                    yield return child;
                    foreach (var nested in Descendants(child))
                        yield return nested;
                }
            }

            var cards = Descendants(doc).OfType<GuideMicrowaveEmbed>().ToArray();
            var results = page == "Chef"
                ? new[] { "DLFoodCarrotAppleSlaw", "DLFoodCornPotatoChowder", "DLFoodRoastedEggplantSpread" }
                : new[] { "DLFoodCarrotAppleSlaw", "DLFoodCornPotatoChowder", "DLFoodRoastedEggplantSpread", "FoodBreadBanana" };
            foreach (var id in results)
            {
                // Recipe headers use the actual localized result prototype name.
                var expected = proto.Index<EntityPrototype>(id).Name;
                Assert.That(cards.Any(card => card.FindControl<RichTextLabel>("ResultName").Text?.Contains(expected) == true),
                    Is.True, $"{page} does not expose a recipe card for {id}.");
            }
        });
        await pair.CleanReturnAsync();
    }
}
