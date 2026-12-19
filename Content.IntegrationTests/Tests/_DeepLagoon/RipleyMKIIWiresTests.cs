using System;
using System.Linq;
using System.Numerics;
using Content.Client.Wires.UI;
using Content.Server.Doors;
using Content.Server.Mech.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Wires;
using Content.Shared.ActionBlocker;
using Content.Shared.Doors.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mech.Components;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Content.Shared.Wires;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class RipleyMKIIWiresTests
{
    [Test]
    public Task SeatedEngineerCanPulseCutAndMendInTheStockPanel() => CheckPanel(true);

    [Test]
    public Task HandheldMultitoolAndWirecuttersWorkInTheStockPanel() => CheckPanel(false);

    private static async Task CheckPanel(bool mounted)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        var mechs = em.System<MechSystem>();
        EntityUid chassis = default, pilot = default, clamp = default, airlock = default;
        NetEntity airlockNet = default;
        Wire bolt = null!;
        var coords = map.GridCoords.Offset(Vector2.UnitX);

        void Select(string quality)
        {
            if (!mounted)
            {
                var hands = em.System<SharedHandsSystem>();
                if (quality == "Cutting")
                    Assert.That(hands.TryDrop(pilot), Is.True);
                var tool = em.SpawnEntity(quality == "Cutting" ? "Wirecutter" : "Multitool", map.GridCoords);
                Assert.That(hands.TryPickupAnyHand(pilot, tool, animate: false), Is.True);
                return;
            }

            var multiple = em.GetComponent<MultipleToolComponent>(clamp);
            var mode = Array.FindIndex(multiple.Entries, entry => entry.Behavior.Contains(quality));
            Assert.That(mode, Is.GreaterThanOrEqualTo(0));
            multiple.CurrentEntry = (uint) mode;
            em.System<SharedToolSystem>().SetMultipleTool(clamp, multiple);
        }

        async Task ClickWire(WiresAction action)
        {
            await pair.Client.WaitAssertion(() =>
            {
                var client = pair.Client.EntMan;
                var ui = client.System<Robust.Client.GameObjects.UserInterfaceSystem>();
                Assert.That(ui.TryGetOpenUi<WiresBoundUserInterface>(
                    client.GetEntity(airlockNet), WiresUiKey.Key, out var panel), Is.True);
                panel!.PerformAction(bolt.Id, action);
            });
            await pair.RunTicksSync(15);
        }

        await pair.Server.WaitAssertion(() =>
        {
            pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), pilot);
            airlock = em.SpawnEntity("Airlock", coords);
            // The test grid has no APC. The bolt actuator requires power even for a wire pulse.
            em.System<PowerReceiverSystem>().SetNeedsPower(airlock, false);
            airlockNet = em.GetNetEntity(airlock);
            if (mounted)
            {
                chassis = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
                clamp = em.SpawnEntity("MechEquipmentRipleyEngineeringClamp", map.GridCoords);
                mechs.InsertEquipment(chassis, clamp);
                Assert.That(mechs.TryInsert(chassis, pilot), Is.True);
                var mech = em.GetComponent<MechComponent>(chassis);
                mech.CurrentSelectedEquipment = clamp;
                em.Dirty(chassis, mech);
            }

            var panel = em.GetComponent<WiresPanelComponent>(airlock);
            Assert.That(em.System<WiresSystem>().TogglePanel(airlock, panel, true, pilot), Is.True);
            bolt = em.GetComponent<WiresComponent>(airlock).WiresList.Single(w => w.Action is DoorBoltWireAction);
            Assert.That(em.GetComponent<DoorBoltComponent>(airlock).BoltsDown, Is.False);
            var blocker = em.System<ActionBlockerSystem>();
            Assert.That(blocker.CanInteract(pilot, airlock), Is.True);
            if (mounted)
            {
                Assert.That(blocker.CanInteract(chassis, airlock), Is.True);
                Assert.That(blocker.CanUseHeldEntity(chassis, clamp), Is.True);
            }
            Select("Pulsing");
            em.System<SharedInteractionSystem>().UserInteraction(pilot, coords, airlock);
            Assert.That(em.System<SharedUserInterfaceSystem>().IsUiOpen(airlock, WiresUiKey.Key, pilot), Is.True);
        });

        await pair.RunTicksSync(20);
        await pair.Server.WaitAssertion(() => Assert.That(em.System<PowerReceiverSystem>().IsPowered(airlock), Is.True));
        await ClickWire(WiresAction.Pulse);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<DoorBoltComponent>(airlock).BoltsDown, Is.True);
            Assert.That(bolt.IsCut, Is.False);
        });

        await ClickWire(WiresAction.Cut);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(bolt.IsCut, Is.False, "Multitool mode is not a cutter.");
            Select("Cutting");
        });

        await ClickWire(WiresAction.Cut);
        await pair.Server.WaitAssertion(() => Assert.That(bolt.IsCut, Is.True));
        await ClickWire(WiresAction.Mend);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(bolt.IsCut, Is.False);
            var panel = em.GetComponent<WiresPanelComponent>(airlock);
            Assert.That(em.System<WiresSystem>().TogglePanel(airlock, panel, false, pilot), Is.True);
            Assert.That(em.System<SharedUserInterfaceSystem>().IsUiOpen(airlock, WiresUiKey.Key, pilot), Is.False);
        });

        await pair.CleanReturnAsync();
    }
}
