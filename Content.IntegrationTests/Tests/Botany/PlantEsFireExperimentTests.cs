using Content.Server.Atmos.EntitySystems;
using Content.Server.Spreader;
using Content.Shared._ES.TileFires;
using Content.Shared.Atmos.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantEsFireExperimentTests
{
    // Keep an extinguished native fire entity in place to exercise the OnFire
    // guard even when an inert tile effect has not been deleted.
    [TestPrototypes]
    private const string PersistentFire = @"
- type: entity
  id: DLTestPersistentEsFire
  parent: ESTileFireStage2
  components:
  - type: Flammable
    deleteOnExtinguish: false
";

    [TestCase("ESTileFire", false, false)]
    [TestCase("ESTileFireStage2", false, false)]
    [TestCase("ESTileFireStage3", false, false)]
    [TestCase("ESTileFireStage4", false, false)]
    [TestCase("ESTileFireStage4", true, false)]
    [TestCase("DLTestPersistentEsFire", false, true)]
    public async Task OnlyLiveEsFireOnTheSameTileCompletesTheCottonExperiment(
        string firePrototype, bool neighboring, bool extinguish)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        var grid = map.Grid.Owner;
        var tile = map.Tile.GridIndices;
        var fireTile = neighboring ? tile + new Vector2i(1, 0) : tile;
        var coords = new EntityCoordinates(grid, tile.X + 0.5f, tile.Y + 0.5f);
        var fireCoords = new EntityCoordinates(grid, fireTile.X + 0.5f, fireTile.Y + 0.5f);
        EntityUid tray = default;
        EntityUid cotton = default;
        EntityUid fire = default;

        await pair.Server.WaitAssertion(() =>
        {
            if (neighboring)
                e.System<SharedMapSystem>().SetTile(map.Grid, fireTile, map.Tile.Tile);

            var atmosphere = e.System<AtmosphereSystem>();
            // Oxygenated ordinary air without fuel gas/hotspot. Isolate the
            // actual ESTileFire behavior from the separate atmospheric route.
            atmosphere.SetSafeGridAtmosphere(grid);
            tray = e.SpawnAtPosition("hydroponicsTray", coords);
            cotton = e.SpawnAtPosition("CottonPlants", coords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, cotton);
            fire = e.SpawnAtPosition(firePrototype, fireCoords);
            if (neighboring)
            {
                // Keep the fire physically on the neighboring tile. We are
                // testing spatial separation, not the random edge spreader.
                e.RemoveComponent<ActiveEdgeSpreaderComponent>(fire);
            }
            Assert.That(e.HasComponent<ESTileFireComponent>(fire), Is.True);
            Assert.That(e.GetComponent<FlammableComponent>(fire).OnFire, Is.True);
            Assert.That(e.GetComponent<TransformComponent>(fire).Anchored, Is.True);
            Assert.That(atmosphere.IsHotspotActive(grid, tile), Is.False);
        });

        await pair.RunSeconds(12);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(cotton));
            Assert.That(e.GetComponent<FlammableComponent>(fire).OnFire, Is.True);
            if (extinguish)
            {
                e.System<FlammableSystem>().Extinguish(fire);
                Assert.That(e.GetComponent<FlammableComponent>(fire).OnFire, Is.False);
                Assert.That(e.IsQueuedForDeletion(fire), Is.False);
            }
        });

        await pair.RunSeconds(16);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(cotton),
                "A living plant cannot finish before the full exposure time.");
        });

        // The experiment commits on a normal growth cycle, not an arbitrary frame.
        await pair.RunSeconds(21);
        await pair.Server.WaitAssertion(() =>
        {
            var atmosphere = e.System<AtmosphereSystem>();
            Assert.That(atmosphere.IsHotspotActive(grid, tile), Is.False);
            var current = e.GetComponent<PlantTrayComponent>(tray).PlantEntity;
            Assert.That(current, Is.Not.Null);
            Assert.That(e.GetComponent<PlantHolderComponent>(current!.Value).Dead, Is.False);
            Assert.That(e.GetComponent<FlammableComponent>(fire).OnFire, Is.EqualTo(!extinguish));
            Assert.That(e.GetComponent<MetaDataComponent>(current.Value).EntityPrototype!.ID,
                Is.EqualTo(neighboring || extinguish ? "CottonPlants" : "PyrottonPlants"));
        });
        await pair.CleanReturnAsync();
    }
}
