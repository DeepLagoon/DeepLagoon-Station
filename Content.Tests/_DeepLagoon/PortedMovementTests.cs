using System.Numerics;
using System.Threading.Tasks;
using Content.Shared.Movement.Systems;
using NUnit.Framework;

namespace Content.Tests._DeepLagoon;

[TestFixture]
public sealed class PortedMovementTests
{
    [TestCase(30)]
    [TestCase(60)]
    [TestCase(120)]
    public void ReleasingMovementPreservesAdditionalVelocity(int frequency)
    {
        var dt = 1f / frequency;
        var run = new Vector2(4.5f, 0f);
        var push = new Vector2(2f, -3f);
        var v = MovementVelocityMath.BrakeOnRelease(run, Vector2.UnitX, 4.5f, 20f, dt);
        var pushed = MovementVelocityMath.BrakeOnRelease(run + push, Vector2.UnitX, 4.5f, 20f, dt);
        Assert.That(Vector2.Distance(pushed, v + push), Is.LessThan(0.00001f));
        Assert.That(MovementVelocityMath.BrakeOnRelease(-push, Vector2.UnitX, 4.5f, 20f, dt), Is.EqualTo(-push));
        var travel = 0f;
        for (var i = 0; i < frequency / 2; i++)
        {
            v = MovementVelocityMath.Calculate(v, Vector2.Zero, 0.005f, dt, 20f, 20f, true);
            travel += v.X * dt;
        }
        Assert.That(travel, Is.InRange(0.03f, 0.05f));
    }

    [Test]
    public void FrictionStopsWithoutReversingVelocity()
    {
        var velocity = MovementVelocityMath.Calculate(new Vector2(4, -3), Vector2.Zero, 0.01f, 1, 10, 0, false);
        Assert.That(velocity, Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void AccelerationRespectsWishSpeedAfterFriction()
    {
        var velocity = MovementVelocityMath.Calculate(new Vector2(2, 0), new Vector2(4, 0), 0.01f, 0.5f, 1, 10, true);
        Assert.That(velocity, Is.EqualTo(new Vector2(4, 0)));
        var drifting = MovementVelocityMath.Calculate(new Vector2(2, 0), new Vector2(4, 0), 0.01f, 0.5f, 1, 10, false);
        Assert.That(drifting, Is.EqualTo(new Vector2(1, 0)));
    }

    [Test]
    public void ParallelEvaluationMatchesSequentialResults()
    {
        const int count = 4096;
        var expected = new Vector2[count];
        var actual = new Vector2[count];
        for (var i = 0; i < count; i++)
            expected[i] = Calculate(i);
        Parallel.For(0, count, i => actual[i] = Calculate(i));
        Assert.That(actual, Is.EqualTo(expected));
    }

    private static Vector2 Calculate(int i) => MovementVelocityMath.Calculate(
        new Vector2(i % 13 - 6, i % 11 - 5), new Vector2(i % 7 - 3, i % 5 - 2),
        0.01f, (i % 4 + 1) / 60f, i % 8, i % 12, i % 3 != 0);
}
