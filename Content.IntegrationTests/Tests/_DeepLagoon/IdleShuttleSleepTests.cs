using System;
using System.Numerics;
using Content.Server.Physics.Controllers;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using System.Reflection;
using Content.Shared.Shuttles.Components;
using Content.Shared.Tag;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed partial class IdleShuttleSleepTests
{
    [RegisterComponent]
    public sealed partial class IdleShuttleInputProbeComponent : Component {}

    private sealed class InputSystem : EntitySystem
    {
        public ShuttleInput Input;
        public EntityUid? Source;
        public int Calls;
        public override void Initialize() => SubscribeLocalEvent<IdleShuttleInputProbeComponent, GetShuttleInputsEvent>(OnInput);
        private void OnInput(EntityUid uid, IdleShuttleInputProbeComponent component, ref GetShuttleInputsEvent args)
        {
            if (uid != Source) return;
            Calls++;
            args.GotInput = true;
            args.Input = Input;
        }
    }

    [Test]
    public async Task ImpactProcessingWakesSleepingCargoWithDisabledCollision()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var item = e.SpawnEntity("CapacitorEconomy2", map.GridCoords);
            var physics = e.System<SharedPhysicsSystem>();
            var body = e.GetComponent<PhysicsComponent>(item);
            e.EnsureComponent<CollisionWakeComponent>(item);
            physics.WakeBody(item, body: body);
            physics.SetAwake((item, body), false);
            Assert.That(body.Awake, Is.False);
            Assert.That(body.CanCollide, Is.False, "Sleeping cargo is stored in sundries, not the collider tree.");
            typeof(ShuttleSystem).GetMethod("ThrowEntitiesOnGrid", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(e.System<ShuttleSystem>(), new object[] { map.Grid.Owner, e.GetComponent<TransformComponent>(map.Grid), Vector2.UnitX * 10 });
            Assert.That(body.Awake, Is.True, "Grid impact must still find and wake sleeping cargo.");
            Assert.That(body.CanCollide, Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false), TestCase(true)]
    public async Task IdlePilotAllowsSleepAndNewInputWakesWithoutDroppingThePilot(bool rotation)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            pair.Server.CfgMan.SetCVar(CVars.SleepAllowed, true);
            pair.Server.CfgMan.SetCVar(CVars.TimeToSleep, .2f);
            var physics = e.System<SharedPhysicsSystem>();
            physics.SetBodyType(map.Grid, BodyType.Dynamic);
            physics.SetFixedRotation(map.Grid, false);
            var body = e.GetComponent<PhysicsComponent>(map.Grid);
            var shuttle = e.EnsureComponent<ShuttleComponent>(map.Grid);
            Array.Fill(shuttle.LinearThrust, 1000f);
            Array.Fill(shuttle.BaseLinearThrust, 1000f);
            Array.Fill(shuttle.RatedBaseLinearThrust, 1000f);
            Array.Fill(shuttle.AccelerationLinearThrust, 1000f);
            Array.Fill(shuttle.AccelerationRatedBaseLinearThrust, 1000f);
            shuttle.AngularThrust = 1000;
            var source = e.SpawnEntity(null, map.GridCoords);
            e.AddComponent<IdleShuttleInputProbeComponent>(source);
            e.System<MoverController>().AddPilot(map.Grid, source);
            var input = e.System<InputSystem>();
            input.Source = source;
            input.Input = new ShuttleInput(Vector2.Zero, 0, 0);
            for (var i = 0; i < 60; i++) physics.Update(1f / 30);
            Assert.That(body.SleepingAllowed, Is.True, "Neutral controls must not prohibit sleep.");
            Assert.That(body.Awake, Is.False);
            Assert.That(e.GetComponent<PilotedShuttleComponent>(map.Grid).InputSources, Does.Contain(source));
            var calls = input.Calls;
            input.Input = new ShuttleInput(Vector2.Zero, 0, 1);
            physics.Update(1f / 30);
            Assert.That(body.SleepingAllowed, Is.True, "Holding brakes at rest must not keep the grid awake.");
            Assert.That(body.Awake, Is.False);
            Assert.That(input.Calls, Is.GreaterThan(calls), "Sleeping ships must still poll control sources.");
            input.Input = rotation ? new ShuttleInput(Vector2.Zero, 1, 0) : new ShuttleInput(Vector2.UnitX, 0, 0);
            physics.Update(1f / 30);
            Assert.That(body.Awake, Is.True);
            Assert.That(body.SleepingAllowed, Is.False);
            Assert.That(rotation ? MathF.Abs(body.AngularVelocity) : body.LinearVelocity.Length(), Is.GreaterThan(0));
        });
        await pair.CleanReturnAsync();
    }
}
