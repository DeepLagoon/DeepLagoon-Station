#nullable enable
using System.IO;
using System.Linq;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Atmos.Piping.Components;
using Content.Server.NodeContainer.NodeGroups;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.CCVar;
using Content.Shared.NodeContainer;
using Robust.Shared.Configuration;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Atmos;

[TestFixture]
public sealed class AirtightGasTest
{
    [Test]
    public async Task ShutterCyclesConserveGasWithPassiveVent()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.AtmosMaxProcessTime, float.MaxValue);
            var entities = server.EntMan;
            var atmos = entities.System<AtmosphereSystem>();
            var airtight = entities.System<AirtightSystem>();
            var grid = map.Grid.Owner;
            var component = entities.EnsureComponent<GridAtmosphereComponent>(grid);
            var overlay = entities.GetComponent<GasTileOverlayComponent>(grid);
            var stage = new Entity<GridAtmosphereComponent, GasTileOverlayComponent, MapGridComponent, TransformComponent>(
                grid, component, overlay, map.Grid.Comp, entities.GetComponent<TransformComponent>(grid));
            var pos = map.Tile.GridIndices;
            var neighbor = pos + new Vector2i(1, 0);
            entities.System<SharedMapSystem>().SetTile(map.Grid, neighbor, map.Tile.Tile);
            var coords = new EntityCoordinates(grid, pos.X + 0.5f, pos.Y + 0.5f);
            var shutter = entities.SpawnAtPosition("ShuttersNormal", coords);
            var vent = entities.SpawnAtPosition("GasPassiveVent", coords);
            var blocker = entities.GetComponent<AirtightComponent>(shutter);
            var node = entities.GetComponent<NodeContainerComponent>(vent).Nodes["pipe"];
            var original = node.NodeGroup;
            var pipe = new GasMixture(200) { Temperature = 300 };
            var batch = new PipeTransferBatch();

            void Revalidate(bool closed)
            {
                airtight.SetAirblocked((shutter, blocker), closed);
                atmos.InvalidateTile(grid, pos);
                Assert.That(atmos.RunProcessingStage(stage, AtmosphereProcessingState.Revalidate), Is.True);
            }

            void Vent()
            {
                var ev = new AtmosDeviceUpdateEvent(1f, (grid, component, overlay), null);
                using var scope = atmos.BeginPipeTransfers(batch);
                entities.EventBus.RaiseLocalEvent(vent, ref ev);
                batch.Commit(atmos);
            }

            try
            {
                node.NodeGroup = new PipeNet { Air = pipe };
                Revalidate(true);
                var adjacent = component.Tiles[neighbor].Air!;
                adjacent.SetMoles(Gas.Tritium, 100);
                Revalidate(false);
                var cell = component.Tiles[pos].Air!;
                Assert.That(cell.TotalMoles, Is.Zero, "A fresh tile must not copy its neighbours.");
                cell.SetMoles(Gas.Nitrogen, 25);
                cell.Temperature = 333;
                for (var i = 0; i < 50; i++)
                {
                    var before = cell.GetMoles(Gas.Nitrogen);
                    var temperature = cell.Temperature;
                    Revalidate(true);
                    Revalidate(true);
                    Assert.That(component.Tiles[pos].Air, Is.Null);
                    Vent();
                    Revalidate(false);
                    Assert.That(component.SealedAir, Does.Not.ContainKey(pos));
                    cell = component.Tiles[pos].Air!;
                    Assert.That(adjacent.GetMoles(Gas.Tritium) + cell.GetMoles(Gas.Tritium) + pipe.GetMoles(Gas.Tritium),
                        Is.EqualTo(100).Within(0.001), $"Tritium after cycle {i + 1}");
                    Assert.That(cell.GetMoles(Gas.Nitrogen), Is.EqualTo(before));
                    Assert.That(cell.Temperature, Is.EqualTo(temperature));
                    Vent();
                    Assert.That(pipe.GetMoles(Gas.Nitrogen), Is.Positive);
                    Assert.That(cell.GetMoles(Gas.Nitrogen) + pipe.GetMoles(Gas.Nitrogen), Is.EqualTo(25).Within(0.001));
                }
            }
            finally
            {
                node.NodeGroup = original;
            }

            Revalidate(true);
            Assert.That(component.SealedAir, Does.ContainKey(pos));
            var sealedCell = component.SealedAir[pos];
            var maps = entities.System<SharedMapSystem>();
            var loader = entities.System<MapLoaderSystem>();
            using var saved = new StringWriter();
            Assert.That(loader.TrySaveGrid(grid, saved), Is.True);
            using var reader = new StringReader(saved.ToString());
            maps.CreateMap(out var destination);
            Assert.That(loader.TryLoadGrid(destination, reader, "sealed gas", out var copy), Is.True);
            var loadedGrid = copy!.Value;
            var loaded = entities.GetComponent<GridAtmosphereComponent>(loadedGrid.Owner);
            var loadedStage = new Entity<GridAtmosphereComponent, GasTileOverlayComponent, MapGridComponent, TransformComponent>(
                loadedGrid.Owner, loaded, entities.GetComponent<GasTileOverlayComponent>(loadedGrid.Owner),
                loadedGrid.Comp, entities.GetComponent<TransformComponent>(loadedGrid.Owner));
            Assert.That(atmos.RunProcessingStage(loadedStage, AtmosphereProcessingState.Revalidate), Is.True);
            Assert.That(loaded.Tiles[pos].Air, Is.Null);
            var loadedShutter = maps.GetAnchoredEntities(loadedGrid, pos)
                .Single(uid => entities.HasComponent<AirtightComponent>(uid));
            airtight.SetAirblocked((loadedShutter, entities.GetComponent<AirtightComponent>(loadedShutter)), false);
            Assert.That(atmos.RunProcessingStage(loadedStage, AtmosphereProcessingState.Revalidate), Is.True);
            var restored = loaded.Tiles[pos].Air!;
            var restoredNeighbor = loaded.Tiles[neighbor].Air!;
            Assert.That(restored.GetMoles(Gas.Nitrogen), Is.EqualTo(sealedCell.GetMoles(Gas.Nitrogen)).Within(0.001));
            Assert.That(restored.Temperature, Is.EqualTo(sealedCell.Temperature).Within(0.001));
            Assert.That(restored.GetMoles(Gas.Tritium), Is.Zero);
            Assert.That(restoredNeighbor.GetMoles(Gas.Tritium), Is.EqualTo(100));

            maps.SetTile(map.Grid, pos, Tile.Empty);
            atmos.InvalidateTile(grid, pos);
            Assert.That(atmos.RunProcessingStage(stage, AtmosphereProcessingState.Revalidate), Is.True);
            Assert.That(component.SealedAir, Does.Not.ContainKey(pos));
            maps.SetTile(map.Grid, pos, map.Tile.Tile);
            atmos.InvalidateTile(grid, pos);
            Assert.That(atmos.RunProcessingStage(stage, AtmosphereProcessingState.Revalidate), Is.True);
            Assert.That(component.Tiles[pos].Air?.TotalMoles ?? 0f, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
