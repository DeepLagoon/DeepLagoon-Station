using System;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.IgnitionSource;
using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.CCVar;
using Content.Shared.IgnitionSource;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantFireExperimentNativeTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task CottonRequiresThirtySecondsOfAtmosphericHotspot(bool burn)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var grid = map.Grid.Owner;
        var tile = map.Tile.GridIndices;
        var e = server.EntMan;
        var atmosphere = e.System<AtmosphereSystem>();
        var plants = e.System<PlantTraySystem>();
        var ignition = e.System<IgnitionSourceSystem>();
        EntityUid tray = default;
        EntityUid cotton = default;
        EntityUid source = default;
        var coords = new EntityCoordinates(grid, tile.X + 0.5f, tile.Y + 0.5f);

        // A contained, normally simulated one-cell test chamber with walls.
        // Unlike SetSafeGridAtmosphere, it does not disable gas/fire processing.
        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.AtmosMaxProcessTime, float.MaxValue);
            var maps = e.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                if (x == 0 && y == 0)
                    continue;
                var adjacent = tile + new Vector2i(x, y);
                maps.SetTile(map.Grid, adjacent, map.Tile.Tile);
                e.SpawnAtPosition("WallSolid", new EntityCoordinates(grid, adjacent.X + 0.5f, adjacent.Y + 0.5f));
            }
        });
        await pair.RunSeconds(1);

        // Feed game gas to the real simulated tile, not a fake experiment
        // progress counter. Periodic replenishment stands in for a fuel supply,
        // keeping a controlled flame alive despite native combustion.
        void Supply(GasMixture air)
        {
            air.SetMoles(Gas.Oxygen, 60f);
            air.SetMoles(Gas.Nitrogen, 100f);
            air.SetMoles(Gas.Plasma, burn ? 10f : 0f);
            air.SetMoles(Gas.Tritium, 0f);
            air.SetMoles(Gas.CarbonDioxide, 0f);
            air.Temperature = 700f;
        }

        TimeSpan start = default;
        await server.WaitAssertion(() =>
        {
            var gas = new GasMixture(Atmospherics.CellVolume);
            Supply(gas);
            atmosphere.SetInitialTileAtmosphere(grid, [tile], gas);
            Assert.That(e.GetComponent<GridAtmosphereComponent>(grid).Simulated, Is.True);
            tray = e.SpawnAtPosition("hydroponicsTray", coords);
            cotton = e.SpawnAtPosition("CottonPlants", coords);
            plants.PlantingPlantInTray(tray, cotton);
            source = e.SpawnAttachedTo(null, coords);
            e.EnsureComponent<IgnitionSourceComponent>(source);
            ignition.SetIgnited(source);
            ignition.Update(0f);
            Assert.That(atmosphere.IsHotspotActive(grid, tile), Is.EqualTo(burn));
            start = server.Timing.CurTime;
        });

        bool changed = false;
        bool reacted = false;
        while (!changed && server.Timing.CurTime - start < TimeSpan.FromSeconds(49))
        {
            await pair.RunSeconds(0.25f);
            await server.WaitAssertion(() =>
            {
                Assert.That(atmosphere.IsHotspotActive(grid, tile), Is.EqualTo(burn),
                    "The test chamber must maintain a genuine hotspot, or no hotspot in the hot-air control.");
                var air = atmosphere.GetTileMixture(grid, map.MapUid, tile);
                Assert.That(air, Is.Not.Null);
                Assert.That(air!.Immutable, Is.False);
                reacted |= air.GetMoles(Gas.CarbonDioxide) > 0;
                Assert.That(e.EntityExists(tray), Is.True);
                var current = e.GetComponent<PlantTrayComponent>(tray).PlantEntity;
                Assert.That(current, Is.Not.Null);
                var holder = e.GetComponent<PlantHolderComponent>(current!.Value);
                Assert.That(holder.Dead, Is.False);
                Assert.That(holder.Health, Is.Positive);
                changed = current.Value != cotton;
                if (changed)
                {
                    Assert.That(burn, Is.True);
                    Assert.That(server.Timing.CurTime - start, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(30)));
                    Assert.That(e.GetComponent<MetaDataComponent>(current.Value).EntityPrototype!.ID, Is.EqualTo("PyrottonPlants"));
                }
                Supply(air);
            });
        }

        Assert.That(changed, Is.EqualTo(burn));
        if (burn)
            Assert.That(reacted, Is.True, "Native plasma combustion, not just an ignition flag, must actually occur.");
        await pair.CleanReturnAsync();
    }
}
