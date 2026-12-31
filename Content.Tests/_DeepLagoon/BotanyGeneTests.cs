using System.Collections.Generic;
using Content.Shared.Botany;
using NUnit.Framework;

namespace Content.Tests._DeepLagoon;

[TestFixture]
public sealed class BotanyGeneTests
{
    [TestCase(PlantGene.Potency, 50f, true)]
    [TestCase(PlantGene.Potency, 50.01f, false)]
    [TestCase(PlantGene.Yield, 6f, true)]
    [TestCase(PlantGene.Yield, 7f, false)]
    [TestCase(PlantGene.Production, 3f, true)]
    [TestCase(PlantGene.Production, 1f, false)]
    [TestCase(PlantGene.Maturation, 1f, true)]
    [TestCase(PlantGene.Lifespan, 250f, true)]
    [TestCase(PlantGene.WaterConsumption, 1f, false)]
    [TestCase(PlantGene.LowHeatTolerance, 300f, false)]
    [TestCase((PlantGene) 255, 1f, false)]
    [TestCase(PlantGene.Endurance, float.NaN, false)]
    public void OrdinaryValue(PlantGene gene, float value, bool expected) =>
        Assert.That(AnalyzerGeneSample.IsOrdinary(gene, value), Is.EqualTo(expected));

    [Test]
    public void BankCountsCopiesIndependentlyForEachExactValue()
    {
        var bank = new List<AnalyzerGeneSample>();
        const PlantGene gene = PlantGene.Yield;
        Assert.That(AnalyzerGeneSample.TryCapture(bank, gene, 4), Is.True);
        Assert.That(AnalyzerGeneSample.TryCapture(bank, gene, 6), Is.True);
        Assert.That(AnalyzerGeneSample.TryCapture(bank, gene, 4), Is.True);
        Assert.That(bank, Is.EqualTo(new[] { new AnalyzerGeneSample(gene, 4, 2), new(gene, 6, 1) }));
        Assert.That(bank[0].CanApply(new() { [gene] = 4 }), Is.False);
        Assert.That(bank[1].CanApply(new() { [gene] = 4 }), Is.True);
        AnalyzerGeneSample.SpendOne(bank, 0);
        Assert.That(bank[0].Count, Is.EqualTo(1));
        AnalyzerGeneSample.SpendOne(bank, 0);
        Assert.That(bank, Has.Count.EqualTo(1));
        Assert.That(AnalyzerGeneSample.TryCapture(bank, gene, 4), Is.True);
    }
}
