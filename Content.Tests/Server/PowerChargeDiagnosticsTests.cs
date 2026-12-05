using Content.Server.Power.EntitySystems;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Server;

[TestFixture]
public sealed class PowerChargeDiagnosticsTests
{
    [TestCase(1400, 2, 3, 4, PowerChargePhase.Calculation)]
    [TestCase(1, 1400, 3, 4, PowerChargePhase.Appearance)]
    [TestCase(1, 2, 1400, 4, PowerChargePhase.UserInterface)]
    [TestCase(1, 2, 3, 1400, PowerChargePhase.Transition)]
    public void SlowStageAndDeviceAreKeptSeparate(double calculation, double appearance,
        double ui, double transition, PowerChargePhase expected)
    {
        var sample = new PowerChargeSample(calculation, appearance, ui, transition);
        Assert.That(sample.SlowestPhase, Is.EqualTo(expected));
        Assert.That(sample.TotalMs, Is.EqualTo(calculation + appearance + ui + transition));
        var report = new PowerChargeDiagnostics();
        report.Add(new EntityUid(1), default);
        report.Add(new EntityUid(2), sample);
        Assert.That(report.Devices, Is.EqualTo(2));
        Assert.That(report.SlowestEntity, Is.EqualTo(new EntityUid(2)));
        Assert.That(report.Slowest, Is.EqualTo(sample));
        Assert.That(report.Totals, Is.EqualTo(sample));
    }

    [Test]
    public void DisabledStageClockDoesNotRetainMeasurements()
    {
        var trace = new PowerChargeTrace(false);
        trace.Next(PowerChargePhase.Appearance);
        trace.Next(PowerChargePhase.Transition);
        Assert.That(trace.Finish(), Is.EqualTo(default(PowerChargeSample)));
    }
}
