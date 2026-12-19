using System;
using System.Linq;
using Content.Server.Mech.Systems;
using Content.Shared._Mono.NaniteOverlay;
using Content.Shared.DoAfter;
using Content.Shared.Mech.Components;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class RipleyMKIIEngineeringModesTests
{
    [Test]
    public async Task ExperimentalApplicatorModeHasFuelAndMountedDiagnosticView()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var tools = em.System<SharedToolSystem>();
        var mechs = em.System<MechSystem>();
        EntityUid chassis = default, pilot = default, clamp = default;
        await server.WaitAssertion(() =>
        {
            chassis = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
            pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            clamp = em.SpawnEntity("MechEquipmentRipleyEngineeringClamp", map.GridCoords);
            var modes = em.GetComponent<MultipleToolComponent>(clamp);
            var pulsing = Array.FindIndex(modes.Entries, mode => mode.Behavior.Contains(SharedToolSystem.PulseQuality));
            var applicating = Array.FindIndex(modes.Entries, mode => mode.Behavior.Contains("Applicating"));
            Assert.That(pulsing, Is.GreaterThanOrEqualTo(0));
            Assert.That(applicating, Is.GreaterThanOrEqualTo(0));

            modes.CurrentEntry = (uint) applicating;
            tools.SetMultipleTool(clamp, modes);
            Assert.That(tools.GetWelderFuelAndCapacity(clamp).fuel.Float(), Is.EqualTo(50f));
            Assert.That(em.System<SharedDoAfterSystem>().TryStartDoAfter(
                new DoAfterArgs(em, pilot, 1f, new CableCuttingFinishedEvent(), pilot, used: clamp) { NeedHand = true }),
                Is.False);

            mechs.InsertEquipment(chassis, clamp);
            Assert.That(mechs.TryInsert(chassis, pilot), Is.True);
            var mech = em.GetComponent<MechComponent>(chassis);
            mech.CurrentSelectedEquipment = clamp;
            em.Dirty(chassis, mech);
        });

        await server.WaitRunTicks(30);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<NaniteOverlayEyeComponent>(pilot), Is.True);
            var modes = em.GetComponent<MultipleToolComponent>(clamp);
            modes.CurrentEntry = (uint) Array.FindIndex(modes.Entries,
                mode => mode.Behavior.Contains(SharedToolSystem.PulseQuality));
            tools.SetMultipleTool(clamp, modes);
        });

        await server.WaitRunTicks(30);
        await server.WaitAssertion(() =>
        {
            Assert.That(tools.HasQuality(clamp, SharedToolSystem.PulseQuality), Is.True);
            Assert.That(em.HasComponent<NaniteOverlayEyeComponent>(pilot), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
