using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Systems;
using Content.Shared.FixedPoint;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class SelectorBalanceTests
{
    [Test]
    public void LongAndLateSynthesisKeepEarlyScalingAndDiminishLateSynergy()
    {
        const string species = "test-plant";
        var properties = EffectCatalog.GeneratorProperties
            .Where(p => p.Kind != NodeKind.Keystone || p.Id is "long" or "latechem")
            .Concat(EffectCatalog.GeneratorProperties.Where(p =>
                p.Kind == NodeKind.Keystone && p.Id is not ("long" or "latechem")).Take(6));
        var map = GenomeMapGenerator.Generate("balance", species, [], properties);
        var chosen = map.Nodes.Where(n => n.PropertyId is "long" or "latechem").Select(n => n.Id).ToArray();
        Assert.That(chosen.Length, Is.EqualTo(2));
        var sample = new GenomeBaseSample(species, 3, 0, 10, 3, 50, 10, 10, 1, 1, 1, 120, 1, false);
        var learned = LearnedGenome.ForMap(map, chosen);

        decimal Chemistry(int n) => GenomeEvaluator.Evaluate(sample, map, learned, n).Stats.OtherSubstances;
        Assert.That(Chemistry(0), Is.EqualTo(6m));
        Assert.That(Chemistry(1), Is.EqualTo(8.96m));
        Assert.That(Chemistry(4), Is.EqualTo(20.72m));
        Assert.That(Chemistry(10), Is.EqualTo(33.2384m));
        Assert.That(Chemistry(20), Is.EqualTo(38.0256m));
        Assert.That(Chemistry(21), Is.GreaterThan(Chemistry(20)));
        Assert.That(Chemistry(int.MaxValue), Is.LessThan(43.12m));
    }

    [TestCase(1, 2)]
    [TestCase(2, 3)]
    [TestCase(3, 4)]
    [TestCase(4, 5)]
    [TestCase(10, 13)]
    [TestCase(0, 0)]
    public void RipenessRewardsEvenSmallCropsOnlyAfterThreeReadyCycles(int native, int expected)
    {
        Assert.That(SelectorRipenessRules.NewBatchAmount(native, 2, true), Is.EqualTo(native));
        Assert.That(SelectorRipenessRules.NewBatchAmount(native, 3, false), Is.EqualTo(native));
        Assert.That(SelectorRipenessRules.NewBatchAmount(native, 3, true), Is.EqualTo(expected));
    }

    [Test]
    public void SynthesisConservesAllAccumulatedReagentsAndAllowsAnyExistingChoice()
    {
        RecipeEntry native = new("Vitamin", new PlantChemQuantity
            { Min = FixedPoint2.New(1), Max = FixedPoint2.New(3), PotencyDivisor = 20, Inherent = true }, true);
        RecipeEntry nativeOther = new("Water", new PlantChemQuantity
            { Min = FixedPoint2.New(2), Max = FixedPoint2.New(5), PotencyDivisor = 50, Inherent = true }, false);
        // Use an acquired reagent whose actual maximum has changed since acquisition.
        RecipeEntry waste = new("Ash", PlantChemistryMutationRules.Adjust(
            PlantChemistryMutationRules.CreateWaste(4, 30), 1, true), false);
        RecipeEntry imported = new("Sugar", new PlantChemQuantity
            { Min = FixedPoint2.New(2), Max = FixedPoint2.New(100), PotencyDivisor = 1, Inherent = false }, false);
        var allReagents = new[] { native, nativeOther, waste, imported };
        foreach (var target in new[] { native.Id, waste.Id, imported.Id })
        {
            Assert.That(SelectiveSynthesisCurve.TryCreate(allReagents, target, out var actual), Is.True);
            Assert.That(actual!.Selected, Is.EqualTo(target));
            Assert.That(actual.Terms.Length, Is.EqualTo(4));
            Assert.That(actual.Min, Is.EqualTo(FixedPoint2.New(6)));
            Assert.That(actual.Max, Is.EqualTo(FixedPoint2.New(113)));
            var consolidated = actual.ToQuantity("TomatoPlants");
            Assert.That(consolidated.SpeciesOnly?.Id, Is.EqualTo("TomatoPlants"));
            for (var p = 0; p <= 11000; p += 13)
            {
                var potency = p / 100f;
                var expected = allReagents.Sum(r => r.Quantity.GetAmount(potency).Value);
                Assert.That(actual.Amount(potency).Value, Is.EqualTo(expected));
                Assert.That(consolidated.GetAmount(potency).Value, Is.EqualTo(expected));
            }
            // A consolidated curve cannot be added back as another source term.
            Assert.That(SelectiveSynthesisCurve.TryCreate(new[] { new RecipeEntry(target, consolidated, false) }, target, out _), Is.False);
        }
        // A line composed entirely of acquired reagents is valid, not a zero-volume source.
        var acquired = new[] { waste, imported };
        Assert.That(SelectiveSynthesisCurve.TryCreate(acquired, imported.Id, out var acquiredCurve), Is.True);
        Assert.That(acquiredCurve!.Terms.Length, Is.EqualTo(2));
        Assert.That(acquiredCurve.Amount(100).Value, Is.EqualTo(acquired.Sum(r => r.Quantity.GetAmount(100).Value)));
        Assert.That(SelectiveSynthesisCurve.TryCreate(allReagents, "Ichor", out _), Is.False);
        var empty = new RecipeEntry("Ash", new PlantChemQuantity { Min = FixedPoint2.Zero, Max = FixedPoint2.Zero, PotencyDivisor = 1 }, false);
        Assert.That(SelectiveSynthesisCurve.TryCreate(new[] { empty }, empty.Id, out _), Is.False);
    }

    [Test]
    public void ProductionEstimateUsesWholeNativeAgeTicksAndAutomaticCollection()
    {
        var stats = new GamePlantStats(3, 50, 8, 2.4m, 25, 100, 1, 1, 1, HarvestType.Repeat, false);
        // ProductionElapsed is strict >; 2.4 requires three age increments, each at 80% per cycle.
        var normal = SelectorForecastInsights.ExpectedFruitPerMinute(stats);
        var self = SelectorForecastInsights.ExpectedFruitPerMinute(stats with { HarvestMode = HarvestType.SelfHarvest });
        Assert.That(normal, Is.EqualTo(3.2m));
        Assert.That(self, Is.EqualTo(12m / 4.75m));
        Assert.That(SelectorForecastInsights.ExpectedFruitPerMinute(stats with { Production = 2m }), Is.EqualTo(normal));
        Assert.That(SelectorForecastInsights.ExpectedFruitPerMinute(stats with { HarvestMode = HarvestType.NoRepeat }), Is.Null);
        Assert.That(SelectorForecastInsights.ExpectedFruitPerMinute(stats with { HarvestMode = null }), Is.Null);
    }

    [Test]
    public void MarginalNodeAssessmentRecognizesCappedPotencyWithoutBlockingOtherBuilds()
    {
        const string species = "test-plant";
        var properties = EffectCatalog.GeneratorProperties.Where(p => p.Kind != NodeKind.Minor || p.Id == "pot");
        var map = GenomeMapGenerator.Generate("potency", species, [], properties);
        var node = map.Nodes.First(n => n.PropertyId == "pot");
        var stats = new GamePlantStats(3, 100, 8, 3, 25, 100, 1, 1, 1, HarvestType.Repeat, false);
        var baseline = new GameGenomeBaseline(species, null, stats, null);
        Assert.That(SelectorForecastInsights.IsNumericallyInactive(baseline, map, new[] {"root"}, Array.Empty<string>(), node, null, null, null), Is.True);
        Assert.That(SelectorForecastInsights.IsNumericallyInactive(baseline with { Stats = stats with { Potency = 95 } },
            map, new[] {"root"}, Array.Empty<string>(), node, null, null, null), Is.False);
    }


    [Test]
    public void SeedExtractionWarningRecognizesNativeAndLearnedSeedlessness()
    {
        const string species = "test-plant";
        var props = EffectCatalog.GeneratorProperties.Where(p => p.Kind != NodeKind.Keystone || p.Id == "seedless")
            .Concat(EffectCatalog.GeneratorProperties.Where(p => p.Kind == NodeKind.Keystone && p.Id != "seedless").Take(7));
        var map = GenomeMapGenerator.Generate("seeds", species, [], props);
        var seedless = map.Nodes.Single(n => n.PropertyId == "seedless");
        Assert.That(SelectorForecastInsights.IsSeedExtractionBlocked(false, map, new[] {"root"}), Is.False);
        Assert.That(SelectorForecastInsights.IsSeedExtractionBlocked(true, map, new[] {"root"}), Is.True);
        Assert.That(SelectorForecastInsights.IsSeedExtractionBlocked(false, map, new[] {"root",seedless.Id}), Is.True);
    }
}
