using System;
using System.Data.Common;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.ShuttleParking;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingLegacyEquipmentTests : RobustIntegrationTest
{
    private async Task<ServerIntegrationInstance> StartParkingServer()
    {
        var options = new ServerIntegrationOptions
        {
            ContentStart = true, LoadTestAssembly = false,
            ContentAssemblies = PoolManager.Instance.ServerAssemblies,
            Options = new() { LoadConfigAndUserData = false },
        };
        foreach (var (name, value) in PoolManager.Instance.DefaultCvars) options.CVarOverrides[name] = value;
        var server = StartServer(options);
        await server.WaitIdleAsync();
        return server;
    }

    [TestCase(true, true, true)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    public async Task OnlyExplicitlyPreservedOriginalEquipmentSurvives(bool approved, bool sameShip, bool survives)
    {
        var server = await StartParkingServer();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var maps = em.System<SharedMapSystem>();
            maps.CreateMap(out var mapId);
            var grid = maps.CreateGridEntity(mapId);
            var tiles = server.ResolveDependency<ITileDefinitionManager>();
            maps.SetTile(grid, Vector2i.Zero, new Tile(tiles["Plating"].TileId));
            var ship = em.EnsureComponent<ParkingShuttleComponent>(grid);
            ship.Identity = Guid.NewGuid();
            var drill = em.SpawnEntity("LaserDrill", new EntityCoordinates(grid, new System.Numerics.Vector2(0.5f, 0.5f)));
            Assert.That(em.GetComponent<TransformComponent>(drill).ParentUid, Is.EqualTo(grid.Owner));
            var original = em.EnsureComponent<ParkingOriginalComponent>(drill);
            original.Identity = Guid.NewGuid();
            original.Shuttle = sameShip ? ship.Identity : Guid.NewGuid();
            if (approved) ship.PreservedRetiredEquipment.Add(original.Identity);
            ship.OriginalItems[original.Identity] = drill;
            typeof(ParkingSystem).GetMethod("RemoveRetiredEquipment", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(em.System<ParkingSystem>(), [grid.Owner]);
            Assert.That(em.EntityExists(drill), Is.EqualTo(survives));
            Assert.That(ship.OriginalItems.ContainsKey(original.Identity), Is.EqualTo(survives));
        });
    }

    [Test]
    public void UpgradeHoldBecomesStoredOnlyWhenTheNewStoreStarts()
    {
        var path = Path.Combine(Path.GetTempPath(), "parking-legacy-" + Guid.NewGuid() + ".db");
        var owner = Guid.NewGuid();
        var slot = Guid.NewGuid();
        try
        {
            using (var store = new ParkingStore(path))
            {
                using var db = (DbConnection) typeof(ParkingStore).GetMethod("FreeParkingConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(store, null)!;
                using var command = db.CreateCommand();
                command.CommandText = "INSERT INTO parking_slots(id,owner,category,phase) VALUES($id,$owner,4,'legacy-restoration-pending')";
                foreach (var (name, value) in new[] { ("$id", slot.ToString()), ("$owner", owner.ToString()) })
                {
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = name;
                    parameter.Value = value;
                    command.Parameters.Add(parameter);
                }
                command.ExecuteNonQuery();
                Assert.That(store.Slot(owner, slot).Phase, Is.EqualTo("legacy-restoration-pending"));
            }
            using var reopened = new ParkingStore(path);
            Assert.That(reopened.Slot(owner, slot).Phase, Is.EqualTo("stored"));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(path + suffix);
        }
    }
}
