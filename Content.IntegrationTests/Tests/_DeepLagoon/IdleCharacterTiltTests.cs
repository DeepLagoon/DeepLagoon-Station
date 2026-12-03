using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Physics.Controllers;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Rotation;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class IdleCharacterTiltTests
{
    [Test]
    public async Task IdleFastPathPreservesTogglesAndClearsTiltWhenMovementIsBlocked()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() => {
            var em = pair.Server.EntMan;
            var entity = em.SpawnEntity("MobHumanDummy", world.GridCoords);
            var mover = em.EnsureComponent<InputMoverComponent>(entity);
            em.EnsureComponent<RotationVisualsComponent>(entity);
            em.EnsureComponent<AppearanceComponent>(entity);
            var appearance = em.System<SharedAppearanceSystem>();
            var controller = em.System<MoverController>();
            var update = typeof(SharedMoverController).GetMethod("UpdateCharacterTilt", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void Tick(MoveButtons pressed = MoveButtons.None) => update.Invoke(controller,
                new object[] { new Entity<InputMoverComponent>(entity, mover), pressed });
            int Tilt() { appearance.TryGetData<int>(entity, RotationVisuals.Tilt, out var value); return value; }
            mover.CanMove = true;
            mover.HeldMoveButtons = MoveButtons.None;
            Tick(); Assert.That(Tilt(), Is.Zero);
            Tick(MoveButtons.TiltLeft); Assert.That(Tilt(), Is.EqualTo(1));
            Tick(); Assert.That(Tilt(), Is.EqualTo(1), "Standing idle retains a latched tilt.");
            Tick(MoveButtons.TiltLeft); Assert.That(Tilt(), Is.Zero);
            Tick(MoveButtons.TiltRight); Assert.That(Tilt(), Is.EqualTo(-1));
            mover.CanMove = false;
            Tick(); Assert.That(Tilt(), Is.Zero);
            Tick(MoveButtons.TiltLeft); Assert.That(Tilt(), Is.Zero);
            mover.CanMove = true;
            Tick(MoveButtons.TiltLeft); Assert.That(Tilt(), Is.EqualTo(1));
            mover.HeldMoveButtons = MoveButtons.Left;
            Tick(); Assert.That(Tilt(), Is.Zero);
            Tick(); Assert.That(Tilt(), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
