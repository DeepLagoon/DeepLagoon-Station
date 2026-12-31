using Content.Client.Botany.UI;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorStressPreviewTests
{
    [Test]
    public void ClientPlanReevaluatesObservedToxinsAgainstProjectedTolerance()
    {
        var map = new BotanySelectorState
        {
            RoundSeed = "preview", SpeciesId = "sample",
            Nodes = [
                new("root", SelectorWireKind.Root, 0, 0, 0, 0, null, null, "root", false, ""),
                new("stress", SelectorWireKind.Major, 0, 0, 0, 0, "stress", null, "stress", false, ""),
                new("toxin", SelectorWireKind.Minor, 0, 0, 0, 0, "toxin", null, "toxin", false, ""),
            ],
            Edges = [new("root", "stress"), new("stress", "toxin")],
        }.ToMap();
        var stats = new GamePlantStats(3, 0, 10, 4, 25, 100, 1, 1, 4, HarvestType.Repeat, false);
        var baseline = new GameGenomeBaseline(map.SpeciesId, null, stats,
            [new RecipeEntry("Nutriment", new PlantChemQuantity { Min = 4, Max = 4, PotencyDivisor = 10 }, true)]);
        var model = new SelectorWindowModel();
        var snapshot = new SelectorWindowSnapshot("s", "p", "r", 1, map, "Plant", baseline, stats,
            4, 0, 0, ["root", "stress"], 100, true, ReadyToxinLevel: 5);
        model.SetSnapshot(snapshot);
        Assert.That(model.Toggle("toxin", false), Is.Not.Null);
        var selected = LearnedGenome.ForMap(map, ["root", "stress", "toxin"]);
        var expected = GameGenomeAdapter.Forecast(baseline, map, selected, 0, true);
        var ordinary = GameGenomeAdapter.Forecast(baseline, map, selected, 0, false);
        Assert.That(expected.ProjectedFoodTotal, Is.GreaterThan(ordinary.ProjectedFoodTotal));
        Assert.That(model.Preview()!.ProjectedFoodTotal, Is.EqualTo(expected.ProjectedFoodTotal));

        // Updating only the actual observation while the window is open preserves the draft,
        // but updates its forecast. Seed samples provide no live observation.
        model.SetSnapshot(snapshot with { StateVersion = 2, ReadyToxinLevel = 6 });
        Assert.That(model.Preview()!.ProjectedFoodTotal, Is.EqualTo(ordinary.ProjectedFoodTotal));
        model.SetSnapshot(snapshot with { StateVersion = 3, ReadyToxinLevel = null });
        Assert.That(model.Preview()!.ProjectedFoodTotal, Is.EqualTo(ordinary.ProjectedFoodTotal));
        Assert.That(model.Plan, Does.Contain("toxin"));
    }
}
