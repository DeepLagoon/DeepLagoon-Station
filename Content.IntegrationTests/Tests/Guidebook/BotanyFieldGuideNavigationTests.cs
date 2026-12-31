using System.Linq;
using Content.Client.Guidebook.Controls;
using Content.Client.UserInterface.Systems.Guidebook;
using Content.Shared.Guidebook;
using Robust.Client.UserInterface;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Guidebook;

[TestFixture]
public sealed class BotanyFieldGuideNavigationTests
{
    [TestCase(1, TestName = "FieldGuideLinksWorkOnConsecutiveClientFrames")]
    [TestCase(6, TestName = "FieldGuideLinksWorkAtNormalClickPace")]
    public async Task FieldGuideRouteAndLanguageLinksOpenLocalPages(int ticksBetweenClicks)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var client = pair.Client;
        GuidebookWindow window = default!;
        await client.WaitIdleAsync();
        await client.WaitAssertion(() =>
        {
            var ui = client.ResolveDependency<IUserInterfaceManager>();
            // Same action as the button in the Deep Lagoon wiki toolbar, not a direct XML open.
            Assert.That(ui.GetUIController<GuidebookUIController>().OpenSource("page:DLBotanyFieldGuide"), Is.True);
            window = ui.WindowRoot.Children.OfType<GuidebookWindow>().Single(w => w.IsOpen);
            Assert.That(window.LastEntry.Id, Is.EqualTo("Botany"));
        });

        try
        {
            var routes = new (string Link, string Page)[]
            {
                ("DLBotanyEnglish", "DLBotanyEnglish"),
                ("DLChefEnglish", "DLChefEnglish"),
                ("DLFoodRecipesEnglish", "DLFoodRecipesEnglish"),
                ("DLFoodRecipesRussian", "FoodRecipes"),
                ("DLFoodRecipesEnglish", "DLFoodRecipesEnglish"),
                ("DLChefEnglish", "DLChefEnglish"),
                ("DLChefRussian", "Chef"),
                ("DLChefEnglish", "DLChefEnglish"),
                ("DLBotanyEnglish", "DLBotanyEnglish"),
                ("DLBotanyRussian", "Botany"),
            };

            foreach (var (link, page) in routes)
            {
                // A real click is delivered on a client frame. Let the native style/layout update
                // run even in the rapid case; no warnings are suppressed or whitelisted.
                await pair.RunTicksSync(ticksBetweenClicks);
                await client.WaitAssertion(() =>
                {
                    Assert.That(window.IsOpen, Is.True);
                    var prototypes = client.ResolveDependency<IPrototypeManager>();
                    var resources = client.ResolveDependency<IResourceManager>();
                    using var document = resources.ContentFileReadText(prototypes.Index<GuideEntryPrototype>(window.LastEntry).Text);
                    Assert.That(document.ReadToEnd(), Does.Contain($"link=\"{link}\""));
                    window.HandleClick(link);
                    Assert.That(window.LastEntry.Id, Is.EqualTo(page), $"Guide link {link} did not navigate.");
                });
            }

            await pair.RunTicksSync(ticksBetweenClicks);
            await client.WaitAssertion(() => Assert.That(window.LastEntry.Id, Is.EqualTo("Botany")));
        }
        finally
        {
            await client.WaitPost(() => window.Close());
            await pair.RunTicksSync(1);
        }

        await pair.CleanReturnAsync();
    }
}
