using Content.Server.Explosion.EntitySystems;
using NUnit.Framework;
using Robust.Shared.Timing;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ExplosionTickBudgetTests
{
    [TestCase(1.7, 1.8, 3, 5, 6, 33, false)]  // Enough time left in this tick.
    [TestCase(1.7, 1.8, 3, 31.5, 0, 33, true)]
    [TestCase(1.7, 1.8, 3, 22, 10, 33, true)]
    [TestCase(1.7, 1.8, 3, 12, 4, 17, true)]  // Faster tick rate.
    [TestCase(1.0, 2.5, 3, 22, 10, 33, false)] // Exact fit.
    [TestCase(0.5, 2.9, 3, 40, 4, 33, false)] // Cheap target.
    [TestCase(0.6, 2.5, 3, 40, 4, 33, true)]
    [TestCase(1.5, 1.5, 3, 40, 4, 33, false)] // Fits the normal slice.
    [TestCase(1.5, 3.0, 3, 40, 4, 33, false)] // Ordinary deadline already reached.
    [TestCase(0.0, 0.9, 1, 40, 4, 33, false)] // First body must make progress.
    [TestCase(0.7, 0.7, 1, 1, 0, 33, true)]   // Explicitly tight budget.
    [TestCase(0.7, 0.7, 1.2, 1, 0, 33, false)]
    [TestCase(1.7, 1.8, 3, 0, 35, 33, false)] // Outside a server tick.
    public void DeferralRequiresPressure(double cost, double elapsed, double slice,
        double tickElapsed, double remaining, double tickBudget, bool expected)
    {
        Assert.That(ExplosionSystem.ShouldDeferBody(cost, elapsed, slice, tickElapsed, remaining, tickBudget),
            Is.EqualTo(expected));
    }

    [TestCase(20u, 19u, 30, 21, 9)]
    [TestCase(20u, 18u, 30, 21, 0)]
    [TestCase(20u, 20u, 30, 21, 0)]
    [TestCase(20u, 19u, 20, 21, 0)]
    [TestCase(20u, 19u, 30, 0, 0)]
    public void OnlyThePreviousTickCanReserveTime(uint tick, uint previous, double total, double end, double expected)
    {
        Assert.That(ExplosionSystem.EstimateRemainingSystems(new GameTick(tick), new GameTick(previous), total, end),
            Is.EqualTo(expected));
    }
}
