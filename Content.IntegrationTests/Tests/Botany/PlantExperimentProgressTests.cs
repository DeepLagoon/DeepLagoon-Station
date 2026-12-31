using System;
using Content.Server.Botany.Systems;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentProgressTests
{
    [Test]
    public void ExposureMustBeContinuous()
    {
        var p = new PlantExperimentProgress();
        p.Observe(true, TimeSpan.Zero);
        p.Consume();
        p.Stress();
        Assert.That(p.Elapsed(TimeSpan.FromSeconds(179), 180), Is.False);
        p.Observe(false, TimeSpan.FromSeconds(179));
        Assert.That(p.Consumed, Is.Zero);
        Assert.That(p.StressCycles, Is.Zero);
        p.Observe(true, TimeSpan.FromSeconds(180));
        Assert.That(p.Elapsed(TimeSpan.FromSeconds(181), 180), Is.False);
        Assert.That(p.Elapsed(TimeSpan.FromSeconds(360), 180), Is.True);
    }
    [Test]
    public void SeparateRecoveriesAndPressureDamage()
    {
        var p = new PlantExperimentProgress();
        p.Recovery(10f, 100f, .2f, .9f);
        p.Recovery(95f, 100f, .2f, .9f);
        p.Recovery(95f, 100f, .2f, .9f);
        Assert.That(p.Recoveries, Is.EqualTo(1));
        p.Recovery(10f, 100f, .2f, .9f);
        p.Recovery(95f, 100f, .2f, .9f);
        Assert.That(p.Recoveries, Is.EqualTo(2));
        Assert.That(PlantExperimentProgress.HyperzineDamage(100, 1), Is.EqualTo(18));
        foreach (var h in new[] {20f, 100f, 250f})
           foreach (var multiplier in new[] {1f, 2f, 4f})
               Assert.That((PlantExperimentProgress.HyperzineDamage(h, multiplier) - 5f - 4f * multiplier)*12f,
                   Is.GreaterThanOrEqualTo(h));
    }
}
