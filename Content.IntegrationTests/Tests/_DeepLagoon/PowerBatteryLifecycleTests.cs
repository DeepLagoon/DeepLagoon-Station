using System.Threading.Tasks;
using System.Numerics;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Power.NodeGroups;
using Content.Shared.Power.Components;
using Content.Shared.NodeContainer;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PowerBatteryLifecycleTests : RobustIntegrationTest
{
    private async Task<ServerIntegrationInstance> StartPowerServer()
    {
        var options = new ServerIntegrationOptions
        {
            ContentStart = true, LoadTestAssembly = false,
            ContentAssemblies = PoolManager.Instance.ServerAssemblies,
            Options = new() { LoadConfigAndUserData = false },
        };
        foreach (var (name, value) in PoolManager.Instance.DefaultCvars)
            options.CVarOverrides[name] = value;
        var server = StartServer(options);
        await server.WaitIdleAsync();
        return server;
    }

    [TestCase("BaseSubstationWall")]
    [TestCase("SMESBasic")]
    [TestCase("APCBasic")]
    public async Task RebuildingWithoutBatteryAndRestoringItKeepsConnectorsConsistent(string prototype)
    {
        var server = await StartPowerServer();
        EntityUid device = default;
        await server.WaitPost(() =>
        {
            var em = server.EntMan;
            var maps = em.System<SharedMapSystem>();
            maps.CreateMap(out var mapId);
            var grid = maps.CreateGridEntity(mapId);
            var tiles = server.ResolveDependency<ITileDefinitionManager>();
            maps.SetTile(grid, Vector2i.Zero, new Tile(tiles["Plating"].TileId));
            device = em.SpawnEntity(prototype, new EntityCoordinates(grid, new Vector2(.5f, .5f)));
        });
        await server.WaitRunTicks(3);

        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            Assert.That(em.HasComponent<PowerNetworkBatteryComponent>(device), Is.True);
            if (em.TryGetComponent<BatteryChargerComponent>(device, out var charger))
                Assert.That(charger.Net, Is.Not.Null);
            if (em.TryGetComponent<BatteryDischargerComponent>(device, out var discharger))
                Assert.That(discharger.Net, Is.Not.Null);
            if (em.TryGetComponent<ApcComponent>(device, out var apc))
                Assert.That(apc.Net, Is.Not.Null);

            em.RemoveComponent<PowerNetworkBatteryComponent>(device);
            if (charger != null)
                Assert.That(charger.Net, Is.Null, "A removed battery must disconnect before its simulation ID is reused");
            if (discharger != null)
                Assert.That(discharger.Net, Is.Null);
            if (apc != null)
                Assert.That(apc.Net, Is.Null);

            var groups = em.System<NodeGroupSystem>();
            foreach (var node in em.GetComponent<NodeContainerComponent>(device).Nodes.Values)
                groups.QueueReflood(node);
        });

        // This was the live exception loop: a node-group rebuild tries to attach
        // the surviving connectors to a battery that no longer exists.
        await server.WaitRunTicks(20);

        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var existingBattery = em.GetComponent<BatteryComponent>(device);
            var charge = existingBattery.CurrentCharge;
            var entry = em.GetComponent<MetaDataComponent>(device).EntityPrototype!.Components["PowerNetworkBattery"];
            em.AddComponents(device, new ComponentRegistry { ["PowerNetworkBattery"] = entry }, removeExisting: false);

            Assert.That(em.GetComponent<BatteryComponent>(device), Is.SameAs(existingBattery));
            Assert.That(existingBattery.CurrentCharge, Is.EqualTo(charge), "Reconnecting must not reset or refill stored charge");
            if (em.TryGetComponent<BatteryChargerComponent>(device, out var charger))
            {
                Assert.That(charger.Net, Is.Not.Null);
                Assert.That(((PowerNet) charger.Net!).Chargers, Has.Exactly(1).SameAs(charger));
            }
            if (em.TryGetComponent<BatteryDischargerComponent>(device, out var discharger))
            {
                Assert.That(discharger.Net, Is.Not.Null);
                Assert.That(((PowerNet) discharger.Net!).Dischargers, Has.Exactly(1).SameAs(discharger));
            }
            if (em.TryGetComponent<ApcComponent>(device, out var apc))
            {
                Assert.That(apc.Net, Is.Not.Null);
                Assert.That(((ApcNet) apc.Net!).Apcs, Has.Exactly(1).SameAs(apc));
            }
        });
        await server.WaitRunTicks(20);
    }
}
