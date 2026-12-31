using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Lathe;
using Content.Server.Lathe.Components;
using Content.Server.Power.Components;
using Content.Shared.Atmos;
using Content.Shared.CCVar;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Research.Prototypes;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanyThermogelActualHeatTests
{
    private const string Gel = "DLBotanicalThermogel";

    [Test]
    public async Task PrintingWithThermogelDepositsLessHeatIntoRealSealedTileGas()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var e = server.EntMan;
        var atmosphere = e.System<AtmosphereSystem>();
        var grid = map.Grid.Owner;
        var dryTile = map.Tile.GridIndices;
        // Adjacent outer walls keep both chambers on one physical grid without joining their air.
        var gelTile = dryTile + new Vector2i(3, 0);
        var centers = new[] { dryTile, gelTile };
        EntityCoordinates Coords(Vector2i tile) => new(grid, tile.X + .5f, tile.Y + .5f);

        // Two separate, normally simulated one-cell chambers. SafeGridAtmosphere is
        // intentionally NOT used: it assigns immutable gas whose temperature cannot change.
        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.AtmosMaxProcessTime, float.MaxValue);
            var maps = e.System<SharedMapSystem>();
            foreach (var center in centers)
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var tile = center + new Vector2i(x, y);
                maps.SetTile(map.Grid, tile, map.Tile.Tile);
                if (x != 0 || y != 0)
                    e.SpawnAtPosition("WallSolid", Coords(tile));
            }
        });
        await pair.RunSeconds(1);

        await server.WaitAssertion(() =>
        {
            Assert.That(e.GetComponent<GridAtmosphereComponent>(grid).Simulated, Is.True);
            var dryLathe = e.SpawnAttachedTo("ProtolatheHyperConvection", Coords(dryTile));
            var gelLathe = e.SpawnAttachedTo("ProtolatheHyperConvection", Coords(gelTile));
            var transforms = e.System<SharedTransformSystem>();
            Assert.That(e.GetComponent<TransformComponent>(dryLathe).GridUid, Is.EqualTo(grid));
            Assert.That(e.GetComponent<TransformComponent>(gelLathe).GridUid, Is.EqualTo(grid));
            Assert.That(transforms.GetGridTilePositionOrDefault(dryLathe), Is.EqualTo(dryTile));
            Assert.That(transforms.GetGridTilePositionOrDefault(gelLathe), Is.EqualTo(gelTile));
            var maps = e.System<SharedMapSystem>();
            Assert.That(maps.GetTileRef(map.Grid, map.Grid.Comp, Coords(dryTile)).Tile.IsEmpty, Is.False);
            Assert.That(maps.GetTileRef(map.Grid, map.Grid.Comp, Coords(gelTile)).Tile.IsEmpty, Is.False);
            var standardAir = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            standardAir.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
            standardAir.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            atmosphere.SetInitialTileAtmosphere(grid, centers, standardAir);
            var dry = atmosphere.GetTileMixture(dryLathe, excite: false)!;
            var wet = atmosphere.GetTileMixture(gelLathe, excite: false)!;
            Assert.That(atmosphere.GetTileMixture(grid, map.MapUid, dryTile), Is.SameAs(dry));
            Assert.That(atmosphere.GetTileMixture(grid, map.MapUid, gelTile), Is.SameAs(wet));
            Assert.That(dry, Is.Not.SameAs(wet));
            Assert.That(dry.Immutable || wet.Immutable, Is.False);
            Assert.That(dry.Volume, Is.EqualTo(wet.Volume));
            Assert.That(dry.TotalMoles, Is.EqualTo(wet.TotalMoles));
            Assert.That(dry.Pressure, Is.EqualTo(wet.Pressure));
            Assert.That(dry.Temperature, Is.EqualTo(wet.Temperature));
            var start = dry.Temperature;
            var startPressure = dry.Pressure;
            var capacity = atmosphere.GetHeatCapacity(dry, applyScaling: true);
            Assert.That(capacity, Is.EqualTo(atmosphere.GetHeatCapacity(wet, applyScaling: true)));
            foreach (var tile in centers)
            {
                var adjacent = atmosphere.GetAdjacentTileMixtures(grid, tile);
                Assert.That(adjacent.MoveNext(out _), Is.False, "Airtight walls must isolate each measured gas tile.");
            }

            var lathes = e.System<LatheSystem>();
            var materials = e.System<SharedMaterialStorageSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var recipe = server.ProtoMan.Index<LatheRecipePrototype>("Jug");
            Assert.That(solutions.TryGetSolution(gelLathe, "lube", out var gelSolution, out var lube), Is.True);
            Assert.That(solutions.TryAddReagent(gelSolution!.Value, Gel, 10), Is.True);

            foreach (var uid in new[] { dryLathe, gelLathe })
            {
                e.GetComponent<ApcPowerReceiverComponent>(uid).Powered = true;
                foreach (var (material, amount) in recipe.Materials)
                    Assert.That(materials.TryChangeMaterialAmount(uid, material, amount * 2), Is.True);
                Assert.That(lathes.TryAddToQueue(uid, recipe, 1), Is.True);
                Assert.That(lathes.TryStartProducing(uid), Is.True);
                Assert.That(e.GetComponent<LatheComponent>(uid).CurrentRecipe?.ID, Is.EqualTo(recipe.ID));
                Assert.That(e.GetComponent<LatheProducingComponent>(uid).ProductionLength, Is.GreaterThan(TimeSpan.FromSeconds(1)));
                Assert.That(e.GetComponent<LatheHeatProducingComponent>(uid).UpdateSpacing, Is.EqualTo(TimeSpan.FromSeconds(1)));
            }
            var duration = e.GetComponent<LatheProducingComponent>(dryLathe).ProductionLength;
            Assert.That(e.GetComponent<LatheProducingComponent>(gelLathe).ProductionLength, Is.EqualTo(duration));

            // Run one genuine native heating update while both machines are printing
            // the same real recipe. No other system can diffuse or cool the gas between
            // these paired measurements, and no helper or heating result is injected.
            Assert.That(atmosphere.GetTileMixture(dryLathe, excite: true), Is.SameAs(dry));
            Assert.That(atmosphere.GetTileMixture(gelLathe, excite: true), Is.SameAs(wet));
            lathes.Update(1f);
            Assert.That(atmosphere.GetTileMixture(dryLathe, excite: false), Is.SameAs(dry));
            Assert.That(atmosphere.GetTileMixture(gelLathe, excite: false), Is.SameAs(wet));
            var dryDelta = dry.Temperature - start;
            var wetDelta = wet.Temperature - start;
            var dryEnergy = capacity * dryDelta;
            var wetEnergy = capacity * wetDelta;
            TestContext.Out.WriteLine($"Actual gas for Jug, duration={duration.TotalSeconds:F2}s, one 1s heating update, volume={dry.Volume:F0}L, moles={dry.TotalMoles:F3}, initial pressure={startPressure:F3}kPa, start={start:F3}K, game heat capacity={capacity:F3}: no gel final={dry.Temperature:F3}K Δ={dryDelta:F3}K energy={dryEnergy:F2}; gel final={wet.Temperature:F3}K Δ={wetDelta:F3}K energy={wetEnergy:F2} remaining={lube!.GetTotalPrototypeQuantity(Gel)}u");
            Assert.That(dryDelta, Is.GreaterThan(0));
            Assert.That(wetDelta, Is.GreaterThan(0).And.LessThan(dryDelta));
            Assert.That(dryEnergy, Is.EqualTo(30000f).Within(1f));
            Assert.That(wetEnergy, Is.EqualTo(12000f).Within(1f));
            Assert.That(wetDelta / dryDelta, Is.EqualTo(.4f).Within(.0001f));
            Assert.That(lube.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(9.8f)));
            Assert.That(dry.TotalMoles, Is.EqualTo(standardAir.TotalMoles));
            Assert.That(wet.TotalMoles, Is.EqualTo(standardAir.TotalMoles));
        });
        await pair.CleanReturnAsync();
    }
}
