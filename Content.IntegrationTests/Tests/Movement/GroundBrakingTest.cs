using System.Numerics;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests.Movement;

public sealed class GroundBrakingTest : MovementTest
{
    protected override int Tiles => 8;
    protected override bool AddWalls => false;

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReleasingDiagonal(bool boosted)
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        for (var x = 0; x <= 3; x++)
        for (var y = 0; y <= 3; y++)
            await SetTile("FloorSteel", SEntMan.GetNetCoordinates(start.Offset(new Vector2(x, y))), MapData.Grid);

        await Server.WaitAssertion(() => SetDiagonal(true));
        await RunSeconds(0.5f);
        var release = Vector2.Zero;
        await Server.WaitAssertion(() =>
        {
            release = SEntMan.GetComponent<TransformComponent>(SPlayer).LocalPosition;
            var velocity = SEntMan.GetComponent<PhysicsComponent>(SPlayer).LinearVelocity;
            Assert.That(velocity.X, Is.EqualTo(velocity.Y).Within(0.01f));
            Assert.That(velocity.Length(), Is.GreaterThan(boosted ? 5.5f : 4f));
            SetDiagonal(false);
        });
        await RunSeconds(0.5f);
        await Server.WaitAssertion(() =>
        {
            var travel = SEntMan.GetComponent<TransformComponent>(SPlayer).LocalPosition - release;
            Assert.That(travel.X, Is.EqualTo(travel.Y).Within(0.001f));
            Assert.That(travel.Length(), Is.InRange(0.03f, 0.065f));
        });

        void SetDiagonal(bool pressed)
        {
            var system = SEntMan.System<SharedMoverController>();
            var mover = SEntMan.GetComponent<InputMoverComponent>(SPlayer);
            if (boosted && pressed)
                system.SetSpeedBoost((SPlayer, mover), 0, true);
            system.SetVelocityDirection((SPlayer, mover), Direction.East, 0, pressed);
            system.SetVelocityDirection((SPlayer, mover), Direction.North, 0, pressed);
        }
    }

    [TestCase("Plating", false)]
    [TestCase("FloorSteel", false)]
    [TestCase("FloorSteel", false, 32767)]
    [TestCase("FloorSteel", false, 65535)]
    [TestCase("FloorIce", false)]
    [TestCase("Plating", true)]
    public async Task ReleasingDirectionOnDeck(string floor, bool pushed, int fraction = 0)
    {
        if (floor != Plating)
        {
            var start = SEntMan.GetCoordinates(PlayerCoords);
            for (var i = 0; i <= Tiles; i++)
                await SetTile(floor, SEntMan.GetNetCoordinates(start.Offset(new Vector2(i, 0))), MapData.Grid);
        }

        await Server.WaitAssertion(() => SetDirection(true));
        await RunSeconds(0.5f);
        var release = Vector2.Zero;
        var speed = 0f;
        await Server.WaitAssertion(() =>
        {
            release = SEntMan.GetComponent<TransformComponent>(SPlayer).LocalPosition;
            var body = SEntMan.GetComponent<PhysicsComponent>(SPlayer);
            speed = body.LinearVelocity.X;
            SetDirection(false);
            if (pushed)
                SEntMan.System<SharedPhysicsSystem>().SetLinearVelocity(SPlayer, body.LinearVelocity + new Vector2(0, 3));
        });

        await RunTicks(1);
        if (pushed)
        {
            await Server.WaitAssertion(() =>
                Assert.That(SEntMan.GetComponent<PhysicsComponent>(SPlayer).LinearVelocity.Y,
                    Is.EqualTo(0.75f).Within(0.001f)));
        }
        await RunSeconds(0.5f);
        await Server.WaitAssertion(() =>
        {
            var travel = SEntMan.GetComponent<TransformComponent>(SPlayer).LocalPosition - release;
            var end = SEntMan.GetComponent<PhysicsComponent>(SPlayer).LinearVelocity;
            TestContext.Progress.WriteLine($"floor={floor} fraction={fraction} push={pushed} speed={speed:F5} travel={travel} end={end}");
            Assert.That(speed, Is.GreaterThan(0.5f));
            if (floor == "FloorIce")
            {
                Assert.That(travel.X / speed, Is.InRange(0.40f, 0.45f));
                Assert.That(end.X / speed, Is.InRange(0.54f, 0.59f));
                return;
            }

            var held = speed * TickPeriod * fraction / ushort.MaxValue;
            Assert.That(travel.X - held, Is.InRange(0.025f, 0.055f));
            Assert.That(travel.Y, Is.EqualTo(pushed ? 0.05f : 0f).Within(0.002f));
            Assert.That(end.Length(), Is.LessThan(0.005f));
        });

        void SetDirection(bool pressed) =>
            SEntMan.System<SharedMoverController>().SetVelocityDirection(
                (SPlayer, SEntMan.GetComponent<InputMoverComponent>(SPlayer)),
                Direction.East, pressed ? (ushort) 0 : (ushort) fraction, pressed);
    }
}
