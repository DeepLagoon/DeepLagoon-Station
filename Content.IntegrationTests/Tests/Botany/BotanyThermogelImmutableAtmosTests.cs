#nullable enable annotations

using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Lathe;
using Content.Server.Lathe.Components;
using Content.Server.Power.Components;
using Content.Shared.Atmos;
using Content.Shared.CCVar;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Materials;
using Content.Shared.Research.Prototypes;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanyThermogelImmutableAtmosTests
{
    private const string Gel = "DLBotanicalThermogel";

    [TestCase(true, TestName = "SafeGridImmutableAirDoesNotWasteThermogel")]
    [TestCase(false, TestName = "SpaceGasImmutableVacuumDoesNotWasteThermogel")]
    public async Task ImmutableAtmosphereDoesNotConsumeCoolantWithoutHeatTransfer(bool safeGrid)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            var atmosphere = e.System<AtmosphereSystem>();
            var tile = map.Tile.GridIndices;
            if (safeGrid)
                atmosphere.SetSafeGridAtmosphere(map.Grid.Owner);
            else
                atmosphere.SetInitialTileAtmosphere(map.Grid.Owner, [tile], GasMixture.SpaceGas);
            var air = atmosphere.GetTileMixture(map.Grid.Owner, map.MapUid, tile)!;
            Assert.That(air.Immutable, Is.True);
            if (safeGrid)
                Assert.That(air.TotalMoles, Is.GreaterThan(0));
            else
                Assert.That(air.TotalMoles, Is.Zero);
            var adjacent = atmosphere.GetAdjacentTileMixtures(map.Grid.Owner, tile);
            while (adjacent.MoveNext(out var other))
                Assert.That(other.Immutable, Is.True, "This fixture must have no mutable target for heat transfer.");
            var start = air.Temperature;

            var machine = e.SpawnAttachedTo("ProtolatheHyperConvection", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(machine).Powered = true;
            var materials = e.System<SharedMaterialStorageSystem>();
            var recipe = server.ProtoMan.Index<LatheRecipePrototype>("Jug");
            foreach (var (material, amount) in recipe.Materials)
                Assert.That(materials.TryChangeMaterialAmount(machine, material, amount * 2), Is.True);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(machine, "lube", out var reservoir, out var lube), Is.True);
            Assert.That(solutions.TryAddReagent(reservoir!.Value, Gel, 10), Is.True);
            var lathes = e.System<LatheSystem>();
            Assert.That(lathes.TryAddToQueue(machine, recipe, 1), Is.True);
            Assert.That(lathes.TryStartProducing(machine), Is.True);
            Assert.That(e.HasComponent<LatheProducingComponent>(machine), Is.True);
            lathes.Update(1f);
            TestContext.Out.WriteLine($"Immutable atmosphere safeGrid={safeGrid}, moles={air.TotalMoles:F3}, temperature {start:F3}K -> {air.Temperature:F3}K, remaining gel={lube!.GetTotalPrototypeQuantity(Gel)}u");
            Assert.That(air.Temperature, Is.EqualTo(start));
            Assert.That(e.HasComponent<LatheProducingComponent>(machine), Is.True, "Immutable atmosphere should not stop normal printing.");
            Assert.That(lube.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(10)),
                "No coolant should be spent when no gas mixture can accept heat.");
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false, TestName = "MutableEmptyVacuumDoesNotWasteThermogel")]
    [TestCase(true, TestName = "MixedAtmosphereRetainsOriginalHeatDistributionAndConsumesGel")]
    public async Task GelRequiresMutableGasWithMatter(bool mixed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var e = server.EntMan;
        var tile = map.Tile.GridIndices;
        var neighborTile = tile + new Vector2i(1, 0);
        if (mixed)
        {
            // A genuinely simulated airtight two-cell chamber. Safe-grid air replaces
            // atmosphere topology, so use live adjacent tiles and set only the neighbor immutable.
            await server.WaitAssertion(() =>
            {
                server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.AtmosMaxProcessTime, float.MaxValue);
                var maps = e.System<SharedMapSystem>();
                for (var x = -1; x <= 2; x++)
                for (var y = -1; y <= 1; y++)
                {
                    var position = tile + new Vector2i(x, y);
                    maps.SetTile(map.Grid, position, map.Tile.Tile);
                    if (y != 0 || (x != 0 && x != 1))
                        e.SpawnAtPosition("WallSolid", new EntityCoordinates(map.Grid.Owner, position.X + .5f, position.Y + .5f));
                }
            });
            await pair.RunSeconds(1);
        }
        await server.WaitAssertion(() =>
        {
            var machine = e.SpawnAttachedTo("ProtolatheHyperConvection", map.GridCoords);
            Assert.That(e.GetComponent<TransformComponent>(machine).GridUid, Is.EqualTo(map.Grid.Owner));
            Assert.That(e.System<SharedTransformSystem>().GetGridTilePositionOrDefault(machine), Is.EqualTo(tile));
            var atmosphere = e.System<AtmosphereSystem>();
            GasMixture? neighbor = null;
            if (mixed)
            {
                Assert.That(e.GetComponent<GridAtmosphereComponent>(map.Grid.Owner).Simulated, Is.True);
                atmosphere.SetInitialTileAtmosphere(map.Grid.Owner, [neighborTile], GasMixture.SpaceGas);
                neighbor = atmosphere.GetTileMixture(map.Grid.Owner, map.MapUid, neighborTile)!;
                Assert.That(neighbor.Immutable, Is.True);
            }
            // In the mixed case the center has real mutable air and all neighbors are immutable.
            // Otherwise it is a completely empty but mutable gas mixture (evacuated chamber).
            var sample = new GasMixture(Atmospherics.CellVolume)
            {
                Temperature = mixed ? Atmospherics.T20C : Atmospherics.TCMB,
            };
            if (mixed)
            {
                sample.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
                sample.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            }
            atmosphere.SetInitialTileAtmosphere(map.Grid.Owner, [tile], sample);
            var air = atmosphere.GetTileMixture(machine, excite: false)!;
            Assert.That(air.Immutable, Is.False);
            Assert.That(air.TotalMoles, Is.EqualTo(sample.TotalMoles));
            var count = 1;
            var sawNeighbor = false;
            var adjacent = atmosphere.GetAdjacentTileMixtures(map.Grid.Owner, tile);
            while (adjacent.MoveNext(out var other))
            {
                Assert.That(other.Immutable || other.TotalMoles == 0, Is.True);
                sawNeighbor |= ReferenceEquals(other, neighbor);
                count++;
            }
            if (mixed)
            {
                Assert.That(count, Is.EqualTo(2), "Only the room's second cell is adjacent through the airtight boundary.");
                Assert.That(sawNeighbor, Is.True, "The native lathe's adjacency includes the actual immutable gas target.");
                Assert.That(air.TotalMoles, Is.GreaterThan(0));
            }
            else
                Assert.That(air.TotalMoles, Is.Zero);
            var start = air.Temperature;
            var capacity = atmosphere.GetHeatCapacity(air, applyScaling: true);

            e.GetComponent<ApcPowerReceiverComponent>(machine).Powered = true;
            var materials = e.System<SharedMaterialStorageSystem>();
            var recipe = server.ProtoMan.Index<LatheRecipePrototype>("Jug");
            foreach (var (material, amount) in recipe.Materials)
                Assert.That(materials.TryChangeMaterialAmount(machine, material, amount * 2), Is.True);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(machine, "lube", out var reservoir, out var lube), Is.True);
            Assert.That(solutions.TryAddReagent(reservoir!.Value, Gel, 10), Is.True);
            var lathes = e.System<LatheSystem>();
            Assert.That(lathes.TryAddToQueue(machine, recipe, 1), Is.True);
            Assert.That(lathes.TryStartProducing(machine), Is.True);
            lathes.Update(1f);
            Assert.That(atmosphere.GetTileMixture(machine, excite: false), Is.SameAs(air));
            TestContext.Out.WriteLine($"Mutable target mixed={mixed}, environmentCount={count}, moles={air.TotalMoles:F3}, temperature {start:F3}K -> {air.Temperature:F3}K, remaining gel={lube!.GetTotalPrototypeQuantity(Gel)}u");
            var expectedEnergy = (mixed ? 12000f : 30000f) / count;
            var expectedTemperature = MathF.Min(Atmospherics.Tmax, start + expectedEnergy / capacity);
            Assert.That(air.Temperature, Is.EqualTo(expectedTemperature).Within(.01f), "Keep the original division by all environment mixtures.");
            Assert.That(lube.GetTotalPrototypeQuantity(Gel), Is.EqualTo(mixed ? FixedPoint2.New(9.8f) : FixedPoint2.New(10)));
            Assert.That(e.HasComponent<LatheProducingComponent>(machine), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
