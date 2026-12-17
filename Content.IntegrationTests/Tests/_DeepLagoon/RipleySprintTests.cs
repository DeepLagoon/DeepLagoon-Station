using Content.Server.Mech.Systems;
using Content.Shared.DragDrop;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.EntitySystems;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class RipleySprintTests
{
    [TestCase("MechEquipmentGrabber")]
    [TestCase("MechEquipmentGrabberSmall")]
    public async Task DraggingAClampOntoTheMechDoesNotStartAPilotEntry(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var mech = em.SpawnEntity("MechRipleyBattery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            var clamp = em.SpawnEntity(prototype, map.GridCoords);
            var drop = new DragDropTargetEvent(pilot, clamp);
            em.EventBus.RaiseLocalEvent(mech, ref drop);
            Assert.That(drop.Handled, Is.False);
            Assert.That(em.GetComponent<MechComponent>(mech).PilotSlot.ContainedEntity, Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PilotCanSprintAndMustPayUntilPowerIsRemoved()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        EntityUid uid = default, pilot = default;
        float chargeAfterStarting = 0;

        await server.WaitAssertion(() =>
        {
            uid = em.SpawnEntity("MechRipleyBattery", map.GridCoords);
            pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            var other = em.SpawnEntity("MobHuman", map.GridCoords);
            var mk2 = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
            Assert.That(em.HasComponent<RipleySprintComponent>(mk2), Is.False);

            var system = em.System<MechSystem>();
            Assert.That(system.TryInsert(uid, pilot), Is.True);
            var sprint = em.GetComponent<RipleySprintComponent>(uid);
            var mech = em.GetComponent<MechComponent>(uid);
            var energy = mech.Energy;
            Assert.That(sprint.ToggleAction, Is.Not.Null);

            var outside = new RipleySprintToggleEvent { Performer = other };
            em.EventBus.RaiseLocalEvent(uid, outside);
            Assert.That(outside.Handled, Is.False);
            Assert.That(mech.Energy, Is.EqualTo(energy));

            var normal = new RefreshMovementSpeedModifiersEvent();
            em.EventBus.RaiseLocalEvent(uid, normal);
            Assert.That(sprint.GetGrabDelay(3f), Is.EqualTo(3f));
            Assert.That(sprint.GetGrabEnergyDelta(-30f), Is.EqualTo(-30f));

            var toggle = new RipleySprintToggleEvent { Performer = pilot };
            em.EventBus.RaiseLocalEvent(uid, toggle);
            Assert.That(toggle.Handled && sprint.Active, Is.True);
            Assert.That((energy - mech.Energy).Float(), Is.EqualTo(1.5f).Within(0.01f));
            chargeAfterStarting = mech.Energy.Float();

            var boosted = new RefreshMovementSpeedModifiersEvent();
            em.EventBus.RaiseLocalEvent(uid, boosted);
            Assert.That(boosted.SprintSpeedModifier, Is.EqualTo(normal.SprintSpeedModifier * 1.35f).Within(0.001f));
            Assert.That(sprint.GetGrabDelay(3f), Is.EqualTo(1.8f).Within(0.01f));
            Assert.That(sprint.GetGrabDelay(2.5f), Is.EqualTo(1.5f).Within(0.01f));
            Assert.That(sprint.GetGrabEnergyDelta(-20f), Is.EqualTo(-25f));
            Assert.That(sprint.GetGrabEnergyDelta(-30f), Is.EqualTo(-37.5f));
        });

        await server.WaitRunTicks(75);
        await server.WaitAssertion(() =>
        {
            var sprint = em.GetComponent<RipleySprintComponent>(uid);
            var mech = em.GetComponent<MechComponent>(uid);
            Assert.That(mech.Energy.Float(), Is.LessThan(chargeAfterStarting));
            em.System<MechSystem>().RemoveBattery(uid, mech);
            Assert.That(sprint.Active, Is.False);
            Assert.That(sprint.GetGrabDelay(3f), Is.EqualTo(3f));
            em.EventBus.RaiseLocalEvent(uid, new RipleySprintToggleEvent { Performer = pilot });
            Assert.That(sprint.Active, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
