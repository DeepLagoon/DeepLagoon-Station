using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.EntityEffects;
using Content.Shared.EntityEffects.Effects.Botany.PlantAttributes;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantOrdinaryMutationBalanceTests
{
    private static readonly ProtoId<RandomPlantMutationListPrototype> OrdinaryMutations = "RandomPlantMutations";

    [TestCase(OrdinaryPlantStat.Endurance, 100f, 20f, 20f, -30f)]
    [TestCase(OrdinaryPlantStat.Lifespan, 50f, 15f, 15f, -22.5f)]
    [TestCase(OrdinaryPlantStat.Potency, 25f, 15f, 15f, -22.5f)]
    [TestCase(OrdinaryPlantStat.Maturation, 8f, 1f, -1f, 1.5f)]
    [TestCase(OrdinaryPlantStat.Production, 6f, 2f, -2f, 3f)]
    public void RollsHaveSignedBenefitRatherThanForcedStatDirection(OrdinaryPlantStat stat, float current, float step,
        float good, float bad)
    {
        var positive = PlantOrdinaryStatMutationRules.Delta(stat, current, current, step, 1, .5f);
        var negative = PlantOrdinaryStatMutationRules.Delta(stat, current, current, step, 0, .25f);
        // Lifespan uses an integer adjustment. A -22.5 raw delta rounds to -22 for this draw.
        if (stat == OrdinaryPlantStat.Lifespan)
            bad = -22;
        Assert.That(positive, Is.EqualTo(good).Within(.0001f));
        Assert.That(negative, Is.EqualTo(bad).Within(.0001f));
    }

    [Test]
    public void YieldUsesUnbiasedStochasticRoundingInsteadOfTruncatingPositiveSteps()
    {
        var counts = new int[4];
        for (var i = 0; i < 1000; i++)
        for (var j = 0; j < 100; j++)
        {
            var delta = PlantOrdinaryStatMutationRules.Delta(OrdinaryPlantStat.Yield, 3, 3, 1,
                (i + .5f) / 1000f, (j + .5f) / 100f);
            Assert.That(delta, Is.InRange(-2f, 1f));
            counts[(int)delta + 2]++;
        }
        // Uniform [-1.5,+1] rounded stochastically: -2 5%, -1 35%, 0 40%, +1 20%.
        foreach (var (actual, expected) in counts.Zip(new[] { 5000, 35000, 40000, 20000 }))
            Assert.That(actual, Is.EqualTo(expected).Within(100));
        Assert.That((-2 * counts[0] - counts[1] + counts[3]) / 100000f, Is.EqualTo(-.25f).Within(.001f));
    }

    [Test]
    public void BoundariesDoNotForceImprovementOrEraseNativeAndLegacyExceptions()
    {
        float Delta(OrdinaryPlantStat stat, float current, float innate, float step, float roll) =>
            PlantOrdinaryStatMutationRules.Delta(stat, current, innate, step, roll, .25f);
        Assert.That(Delta(OrdinaryPlantStat.Yield, 6, 3, 1, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Potency, 50, 10, 15, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Potency, 70, 10, 15, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Potency, 70, 10, 15, 0), Is.EqualTo(-22.5f));
        Assert.That(Delta(OrdinaryPlantStat.Yield, 0, 3, 1, 0), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Yield, 3, 3, 1, 0), Is.LessThan(0));
        Assert.That(Delta(OrdinaryPlantStat.Endurance, 170, 100, 20, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Endurance, 31, 100, 20, 0), Is.EqualTo(-1f));
        Assert.That(Delta(OrdinaryPlantStat.Lifespan, 95, 25, 15, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Lifespan, 90, 90, 15, 1), Is.EqualTo(5f));
        Assert.That(Delta(OrdinaryPlantStat.Maturation, 3, 10, 1, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Maturation, 25, 25, 1, 0), Is.EqualTo(1.5f));
        Assert.That(Delta(OrdinaryPlantStat.Production, 3, 6, 2, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Production, 1, 1, 2, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Production, 2, 1, 2, 1), Is.EqualTo(-1f));
        Assert.That(Delta(OrdinaryPlantStat.Production, 1, 1, 2, 0), Is.EqualTo(3f));
    }

    [Test]
    public async Task OrdinaryMutagenPrototypeDispatchesSixCoreStatsWithNewLawAndUnchangedFrequency()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var table = prototypes.Index(OrdinaryMutations);
            var bodyStats = table.Mutations.Where(m => m.Effect is PlantMutateOrdinaryStat).ToArray();
            Assert.That(bodyStats, Has.Length.EqualTo(6));
            foreach (var entry in bodyStats)
            {
                var effect = (PlantMutateOrdinaryStat)entry.Effect;
                Assert.That(entry.BaseOdds, Is.EqualTo(.036f));
                Assert.That(effect.Step, Is.GreaterThan(0));
                Assert.That(entry.AppliesToPlant, Is.True);
                Assert.That(entry.Persists, Is.False);
            }
            Assert.That(bodyStats.Select(m => ((PlantMutateOrdinaryStat)m.Effect).Stat).Distinct().Count(), Is.EqualTo(6));
            Assert.That(table.Mutations.Count(m => m.Effect is PlantChangeStat), Is.EqualTo(9), "Environmental stat balance is unchanged.");
            Assert.That(table.Mutations.Single(m => m.Name == "ChangeConsumeGasses").BaseOdds, Is.EqualTo(.01f));
            Assert.That(table.Mutations.Single(m => m.Name == "ChangeExudeGasses").BaseOdds, Is.EqualTo(.005f));

            var plant = e.SpawnAttachedTo("TomatoPlants", map.GridCoords);
            var effectSystem = e.System<SharedEntityEffectsSystem>();
            var core = e.GetComponent<PlantComponent>(plant);
            var sawChanged = false;
            for (var i = 0; i < 128; i++)
            {
                foreach (var mutation in bodyStats)
                    Assert.That(effectSystem.TryApplyEffect(plant, mutation.Effect), Is.True);
                sawChanged |= core.Yield != 2 || core.Potency != 10 || core.Maturation != 8f;
                Assert.That(core.Endurance, Is.InRange(30f, 170f));
                Assert.That(core.Yield, Is.InRange(0, 6));
                Assert.That(core.Lifespan, Is.InRange(0f, 95f));
                Assert.That(core.Maturation, Is.InRange(3f, 9.5f));
                Assert.That(core.Production, Is.InRange(3f, 12f));
                Assert.That(core.Potency, Is.InRange(0f, 50f));
            }
            Assert.That(sawChanged, Is.True);

            // A native rapid-fruiting species is not normalized to the ordinary floor.
            var coffee = e.SpawnAttachedTo("DeepLagoonCoffeePlant", map.GridCoords);
            var coffeeGenes = e.GetComponent<PlantComponent>(coffee);
            Assert.That(coffeeGenes.Production, Is.EqualTo(1f));
            var production = bodyStats.Single(m => ((PlantMutateOrdinaryStat)m.Effect).Stat == OrdinaryPlantStat.Production);
            for (var i = 0; i < 32; i++)
            {
                Assert.That(effectSystem.TryApplyEffect(coffee, production.Effect), Is.True);
                Assert.That(coffeeGenes.Production, Is.InRange(1f, 12f));
            }
        });
        await pair.CleanReturnAsync();
    }
}
