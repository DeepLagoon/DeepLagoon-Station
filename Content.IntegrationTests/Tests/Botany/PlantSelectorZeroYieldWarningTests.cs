using System.Numerics;
using System.Reflection;
using Content.Client.Botany.UI;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Selector.Effects;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorZeroYieldWarningTests
{
    [Test]
    public async Task WarningTracksPositiveToZeroDraftAndDoesNotBlockStudy()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var map = new BotanySelectorState
            {
                RoundSeed = "zero-yield-warning", SpeciesId = "TomatoPlants",
                Nodes = [
                    new("root", SelectorWireKind.Root, 0, 0, 0, 0, null, null, "root", false, ""),
                    new("concentration", SelectorWireKind.Keystone, 0, 1, 0, 100, "concentration", null, "concentration", false, ""),
                    new("yield", SelectorWireKind.Minor, 0, 2, 0, 200, "yield", null, "yield", false, ""),
                    new("pot", SelectorWireKind.Minor, 1, 1, 900, 100, "pot", null, "pot", false, ""),
                    new("transition", SelectorWireKind.Transition, 0, 3, 0, 300, null, "BloodTomatoPlants", "transition", false, ""),
                ],
                Edges = [new("root", "concentration"), new("concentration", "yield"),
                    new("root", "pot"), new("concentration", "transition")],
            }.ToMap();
            var stats = new GamePlantStats(1, 10, 10, 4, 25, 100, 1, 1, 4, HarvestType.Repeat, false);
            var baseline = new GameGenomeBaseline(map.SpeciesId, null, stats, []);
            var snapshot = new SelectorWindowSnapshot("s", "p", "r", 1, map, "Tomato", baseline, stats,
                0, 0, 0, ["root"], 200, true);
            using var window = new PlantSelectorWindow();
            window.QuoteRequested += _ => { };
            window.PurchaseRequested += _ => { };
            window.Open(Vector2.Zero);
            T Get<T>(string field) where T : class => (T) typeof(PlantSelectorWindow)
                .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var model = Get<SelectorWindowModel>("_model");
            var planInfo = Get<RichTextLabel>("_planInfo");
            var study = Get<Button>("_study");
            var warning = Loc.GetString("plant-selector-window-plan-zero-yield");
            void HasWarning(bool expected)
            {
                Assert.That(planInfo.GetMessage()!.Contains(warning), Is.EqualTo(expected));
                Assert.That(SelectorForecastInsights.WillLoseYield(model.Snapshot!.CurrentStats,
                    model.Preview()), Is.EqualTo(expected));
            }

            window.SetSnapshot(snapshot);
            HasWarning(false);
            Assert.That(model.Toggle("concentration", false), Is.Not.Null);
            Assert.That(model.Preview()!.Projected.Yield, Is.Zero);
            HasWarning(true);
            Assert.That(study.Disabled, Is.False, "The warning must not forbid a deliberate sacrifice.");

            // A planned +1 restores a real harvest; the warning must clear immediately.
            Assert.That(model.Toggle("yield", false), Is.Not.Null);
            Assert.That(model.Preview()!.Projected.Yield, Is.EqualTo(1));
            HasWarning(false);
            Assert.That(model.Toggle("yield", true), Is.Not.Null);
            HasWarning(true);
            model.Rollback();
            HasWarning(false);

            // A species transition has no same-genome preview and no warning.
            Assert.That(model.Toggle("transition", false), Is.Not.Null);
            Assert.That(model.Preview(), Is.Null);
            HasWarning(false);
            model.Rollback();

            // Comparing against the unmodified baseline here would create a stale warning:
            // this plant was already reduced to zero before making the new draft.
            window.SetSnapshot(snapshot with { StateVersion = 2, Owned = ["root", "concentration"],
                CurrentStats = stats with { Yield = 0 } });
            Assert.That(model.Toggle("pot", false), Is.Not.Null);
            Assert.That(model.Preview()!.Projected.Yield, Is.Zero);
            HasWarning(false);
            window.Close();
        });
        await pair.CleanReturnAsync();
    }
}
