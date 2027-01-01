using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Atmos;
using Content.Shared.Botany.Systems;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantGasMutationTests
{
    [Test]
    public void AllFourteenGasCapsAndFractionalEmission()
    {
        Assert.That(Enum.GetValues<Gas>().Length, Is.EqualTo(14));
        foreach (var gas in Enum.GetValues<Gas>())
        {
            var expected = gas switch
            {
                Gas.Plasma or Gas.Pluoxium or Gas.Tritium => 10f,
                Gas.Frezon or Gas.BZ => 5f,
                Gas.Healium => 2.5f,
                Gas.Nitrium => 1.25f,
                _ => 25f
            };
            Assert.That(PlantGasMutationRules.Cap(gas), Is.EqualTo(expected));
            Assert.That(PlantGasMutationRules.Emit(gas, 100, 100, 1), Is.EqualTo(expected));
            Assert.That(PlantGasMutationRules.Emit(gas, expected / 100, 50, 1), Is.EqualTo(expected / 2).Within(.0001));
            Assert.That(PlantGasMutationRules.Emit(gas, 0, 100, 1), Is.Zero);
            Assert.That(PlantGasMutationRules.Emit(gas, 0.01f, 20, 1), Is.EqualTo(0.2f).Within(.0001));
            Assert.That(PlantGasMutationRules.Emit(gas, 0.01f, 0, 1), Is.Zero);
            Assert.That(PlantGasMutationRules.Emit(gas, expected / 100, 100, 2), Is.EqualTo(expected / 2).Within(.0001));
        }
    }

    [Test]
    public void NitriumAloneHasReducedCapForBothNewAndLegacyGenes()
    {
        Assert.That(PlantGasMutationRules.Emit(Gas.Nitrium, .025f, 100f, 1), Is.EqualTo(1.25f));
        Assert.That(PlantGasMutationRules.Emit(Gas.Nitrium, .0125f, 50f, 1), Is.EqualTo(.625f).Within(.0001f));
        Assert.That(PlantGasMutationRules.Cap(Gas.Healium), Is.EqualTo(2.5f));
        Assert.That(PlantGasMutationRules.Cap(Gas.NitrousOxide), Is.EqualTo(25f));
        var recipe = new Dictionary<Gas, float>();
        for (var i = 0; i < 14; i++)
            Assert.That(PlantGasMutationRules.Mutate(recipe, true, .5f, true, true, _ => 0), Is.True);
        Assert.That(recipe[Gas.Nitrium], Is.EqualTo(.0125f).Within(.0001f));
        Assert.That(recipe[Gas.Healium], Is.EqualTo(.025f).Within(.0001f));
    }

    [Test]
    public void NewAndExistingMutationsNeverDuplicateAndCanRemove()
    {
        var gases = new Dictionary<Gas,float>();
        Assert.That(PlantGasMutationRules.Mutate(gases, true, .5f, false, false, _ => 0), Is.True);
        Assert.That(gases.Count, Is.EqualTo(1));
        Assert.That(gases[Gas.Oxygen], Is.EqualTo(.25f));
        Assert.That(PlantGasMutationRules.Mutate(gases, true, .05f, false, false, _ => 0), Is.True);
        Assert.That(gases[Gas.Oxygen], Is.EqualTo(.2f).Within(.0001));
        Assert.That(PlantGasMutationRules.Mutate(gases, true, .5f, false, false, _ => 0), Is.True);
        Assert.That(gases, Is.Empty);
        for (var i = 0; i < 14; i++)
            Assert.That(PlantGasMutationRules.Mutate(gases, true, .5f, true, true, _ => 0), Is.True);
        Assert.That(gases.Count, Is.EqualTo(14));
        Assert.That(PlantGasMutationRules.Mutate(gases, true, .5f, true, true, _ => 0), Is.False);
        foreach (var (gas, amount) in gases)
            Assert.That(PlantGasMutationRules.Emit(gas, amount, 100, 1), Is.EqualTo(PlantGasMutationRules.Cap(gas)).Within(.0001));
    }

    [Test]
    public void ConsumptionPreservesNativeUnits()
    {
        var gases = new Dictionary<Gas,float>();
        Assert.That(PlantGasMutationRules.Mutate(gases, false, .5f, true, true, _ => 0), Is.True);
        Assert.That(gases[Gas.Oxygen], Is.EqualTo(.5f));
        Assert.That(PlantGasMutationRules.Mutate(gases, false, .25f, false, true, _ => 0), Is.True);
        Assert.That(gases[Gas.Oxygen], Is.EqualTo(.75f));
        Assert.That(PlantGasMutationRules.Mutate(gases, false, .5f, false, false, _ => 0), Is.True);
        Assert.That(gases[Gas.Oxygen], Is.EqualTo(.25f));
        Assert.That(PlantGasMutationRules.Mutate(gases, false, .5f, false, false, _ => 0), Is.True);
        Assert.That(gases, Is.Empty);
    }
}
