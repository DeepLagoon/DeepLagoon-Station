using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Holopad;
using Content.Server.Atmos.Monitor.Systems;
using Content.Server.Atmos.Monitor.Components;
using Content.Server.Power.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Consoles;
using Content.Shared.Atmos.Monitor;
using Content.Shared.Atmos.Monitor.Components;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Holopad;
using Content.Shared.Pinpointer;
using Content.Shared.Telephone;
using Content.Shared.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class BackgroundConsoleRefreshTests
{
    [Test]
    public async Task ClosedHolopadsRefreshBeforeOpeningAndStillUnlinkOutOfRangeUsers()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected=false, Destructive=true, InLobby=true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var ui = em.System<SharedUserInterfaceSystem>();
            var holopads = em.System<HolopadSystem>();
            var transforms = em.System<SharedTransformSystem>();
            var source = em.SpawnEntity("Holopad", map.GridCoords);
            var target = em.SpawnEntity("Holopad", map.GridCoords);
            void PowerIndependent(EntityUid pad) => typeof(TelephoneComponent)
                .GetField(nameof(TelephoneComponent.RequiresPower))!
                .SetValue(em.GetComponent<TelephoneComponent>(pad), false);
            foreach (var pad in new[] { source, target })
                PowerIndependent(pad);
            var actor = em.SpawnEntity("MobHuman", map.GridCoords);
            var open = new BeforeActivatableUIOpenEvent(actor);
            em.EventBus.RaiseLocalEvent(source, open);
            Assert.That(ui.TryGetUiState<HolopadBoundInterfaceState>(source, HolopadUiKey.InteractionWindow, out var initial), Is.True);
            Assert.That(initial!.Holopads.ContainsKey(em.GetNetEntity(target)), Is.True);
            var extra = em.SpawnEntity("Holopad", map.GridCoords);
            PowerIndependent(extra);
            holopads.Update(1.1f);
            Assert.That(ui.TryGetUiState<HolopadBoundInterfaceState>(source, HolopadUiKey.InteractionWindow, out var closed), Is.True);
            Assert.That(closed, Is.SameAs(initial), "Closed pads must not rebuild their complete catalogue every second.");
            em.EventBus.RaiseLocalEvent(source, new BeforeActivatableUIOpenEvent(actor));
            Assert.That(ui.TryGetUiState<HolopadBoundInterfaceState>(source, HolopadUiKey.InteractionWindow, out var opened), Is.True);
            Assert.That(opened!.Holopads.ContainsKey(em.GetNetEntity(extra)), Is.True, "First open must see devices added while closed.");
            var link = typeof(HolopadSystem).GetMethod("LinkHolopadToUser", BindingFlags.NonPublic | BindingFlags.Instance)!;
            link.Invoke(holopads, [new Entity<HolopadComponent>(source, em.GetComponent<HolopadComponent>(source)), (EntityUid?)actor]);
            transforms.SetCoordinates(actor, new EntityCoordinates(map.MapUid, new Vector2(100, 100)));
            holopads.Update(1.1f);
            Assert.That(em.GetComponent<HolopadComponent>(source).User, Is.Null, "Range enforcement remains active even with a closed UI.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SharedAtmosDeviceScanMatchesAllThreeGroupsAndPowerStates()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected=false, Destructive=true, InLobby=true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var transforms = em.System<SharedTransformSystem>();
            em.EnsureComponent<NavMapComponent>(map.Grid.Owner);
            var groups = new[] { AtmosAlertsComputerGroup.AirAlarm, AtmosAlertsComputerGroup.FireAlarm, AtmosAlertsComputerGroup.Gaslock };
            foreach (var group in groups)
            {
                var uid = em.SpawnEntity("AirAlarm", map.GridCoords);
                typeof(AtmosAlertsDeviceComponent).GetField(nameof(AtmosAlertsDeviceComponent.Group))!
                    .SetValue(em.GetComponent<AtmosAlertsDeviceComponent>(uid), group);
                em.EnsureComponent<DeviceNetworkComponent>(uid);
                em.GetComponent<AtmosAlarmableComponent>(uid).LastAlarmState = AtmosAlarmType.Emagged;
                em.RemoveComponent<ApcPowerReceiverComponent>(uid);
                Assert.That(transforms.AnchorEntity(uid), Is.True);
            }
            var unpowered = em.SpawnEntity("AirAlarm", map.GridCoords);
            em.GetComponent<AtmosAlarmableComponent>(unpowered).LastAlarmState = AtmosAlarmType.Danger;
            Assert.That(transforms.AnchorEntity(unpowered), Is.True);
            var method = typeof(AtmosAlertsComputerSystem).GetMethod("GetAlarmStateData", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var system = em.System<AtmosAlertsComputerSystem>();
            AtmosAlertsComputerEntry[] Read(AtmosAlertsComputerGroup? group)
                => ((System.Collections.Generic.List<AtmosAlertsComputerEntry>)method.Invoke(system, [map.Grid.Owner, group])!).ToArray();
            var combined = Read(null);
            Assert.That(combined, Has.Length.EqualTo(4));
            Assert.That(combined, Is.EquivalentTo(groups.SelectMany(group => Read(group))));
            Assert.That(combined.Single(e => e.NetEntity == em.GetNetEntity(unpowered)).AlarmState, Is.EqualTo(AtmosAlarmType.Invalid));
            Assert.That(combined.Where(e => e.NetEntity != em.GetNetEntity(unpowered)).All(e => e.AlarmState == AtmosAlarmType.Normal), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
