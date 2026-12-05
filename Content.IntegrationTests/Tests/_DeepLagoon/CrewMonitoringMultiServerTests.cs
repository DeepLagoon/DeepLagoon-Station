using System.Linq;
using System.Numerics;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.DeviceNetwork.Components;
using Content.Server.Medical.CrewMonitoring;
using Content.Server.Medical.SuitSensors;
using Content.Server.Power.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Medical.CrewMonitoring;
using Content.Shared.Medical.SuitSensor;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Server.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CrewMonitoringMultiServerTests
{
    [Test]
    public async Task IdleMonitoringServersDoNotEraseTheActiveServersCrew()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid monitor = default;
        NetEntity sensor = default;
        var servers = new System.Collections.Generic.List<EntityUid>();
        await pair.Server.WaitAssertion(() =>
        {
            var coords = map.GridCoords;
            monitor = em.SpawnEntity("ComputerCrewMonitoring", coords);
            em.System<PowerReceiverSystem>().SetNeedsPower(monitor, false);
            AddServer();
            var crew = em.SpawnEntity("MobSynth", coords);
            var uniform = em.SpawnEntity("ClothingUniformJumpsuitColorGrey", coords);
            Assert.That(em.System<InventorySystem>().TryEquip(crew, uniform, "jumpsuit", force: true), Is.True);
            em.System<MobStateSystem>().ChangeMobState(crew, MobState.Dead);
            em.System<SuitSensorSystem>().SetSensor((uniform, em.GetComponent<SuitSensorComponent>(uniform)), SuitSensorMode.SensorCords);
            sensor = em.GetNetEntity(uniform);
            var observer = em.SpawnEntity("MobObserver", coords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Player!, observer);
            em.System<UserInterfaceSystem>().OpenUi(monitor, CrewMonitoringUIKey.Key, observer);
        });
        await pair.RunTicksSync(450);
        await pair.Server.WaitAssertion(() =>
        {
            AssertCrewPresent();
            for (var i = 0; i < 5; i++) AddServer();
        });
        await pair.RunTicksSync(450);
        await pair.Server.WaitAssertion(() =>
        {
            var active = servers.Count(server => em.System<SingletonDeviceNetServerSystem>().IsActiveServer(server));
            TestContext.Out.WriteLine($"Monitoring servers: {servers.Count}; active servers: {active}");
            AssertCrewPresent();
            // A ship's original server can lose power while other ships' servers remain online.
            em.System<PowerReceiverSystem>().SetNeedsPower(servers[0], true);
        });
        await pair.RunTicksSync(900);
        await pair.Server.WaitAssertion(() =>
        {
            var active = servers.Count(server => em.System<SingletonDeviceNetServerSystem>().IsActiveServer(server));
            TestContext.Out.WriteLine($"After original server loses power: active servers: {active}");
            Assert.Multiple(() =>
            {
                AssertCrewPresent();
                Assert.That(active, Is.EqualTo(1), "Idle servers must not broadcast competing empty crew lists");
            });
            em.System<PowerReceiverSystem>().SetNeedsPower(servers[0], false);
        });
        await pair.RunTicksSync(450);
        await pair.Server.WaitAssertion(() =>
        {
            AssertCrewPresent();
            Assert.That(servers.Count(server => em.System<SingletonDeviceNetServerSystem>().IsActiveServer(server)), Is.EqualTo(1));
            var primary = servers.Single(server => em.System<SingletonDeviceNetServerSystem>().IsActiveServer(server));
            servers.Remove(primary);
            em.DeleteEntity(primary);
        });
        await pair.RunTicksSync(900);
        await pair.Server.WaitAssertion(() =>
        {
            AssertCrewPresent();
            Assert.That(servers.Count(server => em.System<SingletonDeviceNetServerSystem>().IsActiveServer(server)), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();

        void AddServer()
        {
            var coordinates = map.GridCoords;
            EntityUid? incomingMap = null;
            if (servers.Count > 0)
            {
                incomingMap = em.System<SharedMapSystem>().CreateMap();
                coordinates = new EntityCoordinates(incomingMap.Value, Vector2.Zero);
            }
            var server = em.SpawnEntity("CrewMonitoringServer", coordinates);
            em.System<PowerReceiverSystem>().SetNeedsPower(server, false);
            if (incomingMap is { } origin)
            {
                Assert.That(em.System<SingletonDeviceNetServerSystem>().TryGetActiveServerAddress<CrewMonitoringServerComponent>(
                    em.GetComponent<TransformComponent>(origin).MapID, out _), Is.True);
                // Parked ships saved by the old build can restore an active, connected server.
                var network = em.System<DeviceNetworkSystem>();
                var device = em.GetComponent<DeviceNetworkComponent>(server);
                Assert.That(network.IsDeviceConnected(server, device) || network.ConnectDevice(server, device), Is.True);
#pragma warning disable RA0002 // Reproduce the legacy serialized active flag before the arriving grid is reconciled.
                em.GetComponent<SingletonDeviceNetServerComponent>(server).Active = true;
#pragma warning restore RA0002
                em.System<SharedTransformSystem>().SetCoordinates(server, map.GridCoords);
                em.DeleteEntity(origin);
            }
            servers.Add(server);
        }

        void AssertCrewPresent()
        {
            Assert.That(em.System<UserInterfaceSystem>().TryGetUiState<CrewMonitoringState>(monitor, CrewMonitoringUIKey.Key, out var state), Is.True);
            TestContext.Out.WriteLine($"Monitor readings: {state!.Sensors.Count}; expected sensor: {sensor}");
            Assert.That(state.Sensors.Any(status => status.SuitSensorUid == sensor), Is.True,
                "A powered, connected suit sensor must remain visible after idle servers are added");
        }
    }
}
