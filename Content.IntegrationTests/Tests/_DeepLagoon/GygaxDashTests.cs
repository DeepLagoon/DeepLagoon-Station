using System.Numerics;
using Content.Server.Doors.Systems;
using Content.Server.Mech.Systems;
using Content.Server.Power.EntitySystems;
using Content.Shared._Goobstation.Wizard.Projectiles;
using Content.Shared.Actions;
using Content.Shared.Doors.Components;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class GygaxDashTests
{
    [Test]
    public async Task DashRespectsAnOpeningAirlockWhileItStillCollides()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid mech = default, door = default;
        await pair.Server.WaitAssertion(() =>
        {
            for (var x = 1; x <= 6; x++)
                em.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);
            var spawn = map.GridCoords.Offset(new Vector2(0.5f, 0.5f));
            mech = em.SpawnEntity("MechGygaxBattery", spawn);
            var pilot = em.SpawnEntity("MobHuman", spawn);
            Assert.That(em.System<MechSystem>().TryInsert(mech, pilot), Is.True);
            door = em.SpawnEntity("Airlock", spawn.Offset(new Vector2(2, 0)));
            em.System<PowerReceiverSystem>().SetNeedsPower(door, false);
            em.System<DoorSystem>().StartOpening(door);
            Assert.That(em.GetComponent<DoorComponent>(door).State, Is.EqualTo(DoorState.Opening));
            var mover = em.GetComponent<InputMoverComponent>(mech);
            mover.HeldMoveButtons = MoveButtons.Right;
            var dash = em.GetComponent<GygaxDashComponent>(mech);
            var action = em.GetComponent<InstantActionComponent>(dash.Action!.Value);
            em.System<SharedActionsSystem>().PerformAction(pilot, null, dash.Action.Value, action, action.Event,
                pair.Server.ResolveDependency<IGameTiming>().CurTime, predicted: false);
            mover.HeldMoveButtons = MoveButtons.None;
            Assert.That(action.Cooldown, Is.Not.Null);
        });
        await pair.Server.WaitRunTicks(12);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<DoorComponent>(door).Partial, Is.False);
            Assert.That(em.GetComponent<TransformComponent>(mech).LocalPosition.X, Is.GreaterThan(0.5f).And.LessThan(2f));
        });
        await pair.Server.WaitRunTicks(35);
        await pair.Server.WaitAssertion(() => Assert.That(em.GetComponent<DoorComponent>(door).State, Is.EqualTo(DoorState.Open)));
        await pair.CleanReturnAsync();
    }

    [TestCase(MoveButtons.Left, -1f, 0f, true)]
    [TestCase(MoveButtons.Right, 1f, 0f, false)]
    [TestCase(MoveButtons.Up, 0f, 1f, false)]
    [TestCase(MoveButtons.Down, 0f, -1f, false)]
    [TestCase(MoveButtons.Up | MoveButtons.Right, 0.70710678f, 0.70710678f, false)]
    [TestCase(MoveButtons.Down | MoveButtons.Left, -0.70710678f, -0.70710678f, false)]
    public async Task PilotActionNormalizesDirectionAndPaysOnce(MoveButtons direction, float x, float y, bool useRecentDirection)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var origin = map.GridCoords.Offset(new Vector2(0.5f, 0.5f));
            var gygax = em.SpawnEntity("MechGygaxBattery", origin);
            var pilot = em.SpawnEntity("MobHuman", origin);
            var dark = em.SpawnEntity("MechGygaxSyndie", origin);
            Assert.That(em.HasComponent<GygaxDashComponent>(dark), Is.True);
            var ripley = em.SpawnEntity("MechRipley2Battery", origin);
            Assert.That(em.HasComponent<GygaxDashComponent>(ripley), Is.False);
            Assert.That(em.System<MechSystem>().TryInsert(gygax, pilot), Is.True);

            var dash = em.GetComponent<GygaxDashComponent>(gygax);
            Assert.That(dash.Action, Is.Not.Null);
            var action = em.GetComponent<InstantActionComponent>(dash.Action!.Value);
            var mech = em.GetComponent<MechComponent>(gygax);
            var mover = em.GetComponent<InputMoverComponent>(gygax);
            var body = em.GetComponent<PhysicsComponent>(gygax);
            var actions = em.System<SharedActionsSystem>();
            var now = server.ResolveDependency<IGameTiming>().CurTime;
            var energy = mech.Energy;

            void Perform() => actions.PerformAction(pilot, null, dash.Action.Value, action, action.Event, now, predicted: false);

            mover.HeldMoveButtons = MoveButtons.None;
            Perform();
            Assert.That(mech.Energy, Is.EqualTo(energy));
            Assert.That(action.Cooldown, Is.Null);
            Assert.That(em.HasComponent<TrailComponent>(gygax), Is.False);

            mover.HeldMoveButtons = direction;
            mech.PowerDisabledUntil = now + TimeSpan.FromSeconds(1);
            Perform();
            Assert.That(mech.Energy, Is.EqualTo(energy));
            Assert.That(action.Cooldown, Is.Null);
            Assert.That(em.HasComponent<TrailComponent>(gygax), Is.False);
            mech.PowerDisabledUntil = TimeSpan.Zero;

            if (useRecentDirection)
            {
                dash.LastDirection = new Vector2(x, y);
                dash.LastDirectionAt = now;
                mover.HeldMoveButtons = MoveButtons.Left | MoveButtons.Right;
                Perform();
                Assert.That(mech.Energy, Is.EqualTo(energy));
                Assert.That(action.Cooldown, Is.Null);
                mover.HeldMoveButtons = MoveButtons.None;
            }

            Perform();
            Assert.That((energy - mech.Energy).Float(), Is.EqualTo(dash.EnergyCost).Within(0.01f));
            Assert.That(body.LinearVelocity.X, Is.EqualTo(x * dash.DashSpeed).Within(0.01f));
            Assert.That(body.LinearVelocity.Y, Is.EqualTo(y * dash.DashSpeed).Within(0.01f));
            Assert.That(action.Cooldown!.Value.Item2, Is.EqualTo(dash.ReadyAt));
            Assert.That(dash.FiringLockedUntil, Is.GreaterThan(now));
            Assert.That(dash.DashMotionUntil, Is.EqualTo(now + dash.DashDuration));
            Assert.That(em.GetComponent<TrailComponent>(gygax).RenderedEntity, Is.EqualTo(gygax));

            var paid = mech.Energy;
            Perform();
            Assert.That(mech.Energy, Is.EqualTo(paid));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DashMovesTheChassisAcrossSeveralPhysicsTicksWithoutHeldInput()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var transforms = em.System<SharedTransformSystem>();
        EntityUid gygax = default;
        Vector2 start = default;

        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            for (var x = -2; x <= 6; x++)
            for (var y = -2; y <= 2; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var spawn = map.GridCoords.Offset(new Vector2(0.5f, 0.5f));
            gygax = em.SpawnEntity("MechGygaxBattery", spawn);
            var pilot = em.SpawnEntity("MobHuman", spawn);
            Assert.That(em.System<MechSystem>().TryInsert(gygax, pilot), Is.True);
            start = transforms.GetWorldPosition(gygax);

            var mover = em.GetComponent<InputMoverComponent>(gygax);
            mover.HeldMoveButtons = MoveButtons.Right;
            var dash = em.GetComponent<GygaxDashComponent>(gygax);
            var action = em.GetComponent<InstantActionComponent>(dash.Action!.Value);
            var now = server.ResolveDependency<IGameTiming>().CurTime;
            em.System<SharedActionsSystem>().PerformAction(pilot, null, dash.Action.Value, action, action.Event, now,
                predicted: false);
            mover.HeldMoveButtons = MoveButtons.None;
            Assert.That(transforms.GetWorldPosition(gygax), Is.EqualTo(start),
                "Activating the dash must not directly change the chassis position.");
        });

        await server.WaitRunTicks(4);
        var earlyX = 0f;
        await server.WaitAssertion(() =>
        {
            earlyX = transforms.GetWorldPosition(gygax).X - start.X;
            Assert.That(earlyX, Is.GreaterThan(0.1f).And.LessThan(2.4f));
        });

        await server.WaitRunTicks(4);
        await server.WaitAssertion(() =>
        {
            var displacement = transforms.GetWorldPosition(gygax) - start;
            Assert.That(displacement.X, Is.GreaterThan(earlyX + 0.1f),
                "Later physics ticks must continue moving the chassis rather than jumping to the final position.");
            Assert.That(MathF.Abs(displacement.Y), Is.LessThan(0.1f));
        });
        await pair.CleanReturnAsync();
    }
}
