using Content.Server._DeepLagoon.Salvage;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ExpeditionRtgSupplyTests
{
    [TestCase(0, 0.0, 0)]
    [TestCase(1, 0.0, 1)]
    [TestCase(2, 0.0, 1)]
    [TestCase(3, 0.0, 1)]
    [TestCase(4, 0.0, 1)]
    [TestCase(7, 0.0, 1)]
    [TestCase(8, 0.0, 2)]
    [TestCase(12, 0.499999, 3)]
    [TestCase(12, 0.5, 0)]
    [TestCase(1, 0.999999, 0)]
    public void SuccessfulSupplyIsQuarteredWithMinimumOneAndFailedSupplyIsEmpty(int original, double roll, int expected)
        => Assert.That(ExpeditionRtgSupplySystem.RetainedCount(original, roll), Is.EqualTo(expected));

    [Test]
    public void ExactlyHalfOfOtherwiseSuccessfulExpeditionsKeepTheirRtgSupply()
    {
        var positive = 0;
        for (var i = 0; i < 1000; i++)
            if (ExpeditionRtgSupplySystem.RetainedCount(20, i / 1000d) > 0) positive++;
        Assert.That(positive, Is.EqualTo(500));
    }
}
