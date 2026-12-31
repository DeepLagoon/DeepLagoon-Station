using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Materials;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BumanCryostasisProcessingTests
{
    [Test]
    public async Task ModuleControlsIndustrialReactionsAndHarvestSurvivesActualReclaim()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var slots = e.System<ItemSlotsSystem>();
            var machine = e.SpawnEntity("ReagentGrinderIndustrial", map.GridCoords);
            var module = e.SpawnEntity("DLGrinderCryostasisModule", map.GridCoords);
            Assert.That(solutions.TryGetSolution(machine, "output", out _, out var output), Is.True);
            Assert.That(output!.CanReact, Is.True);
            Assert.That(slots.TryInsert(machine, "dlCryostasis", module, null), Is.True);
            Assert.That(output.CanReact, Is.False);
            Assert.That(slots.TryEject(machine, "dlCryostasis", null, out var returned), Is.True);
            Assert.That(returned, Is.EqualTo(module));
            Assert.That(output.CanReact, Is.True);
            Assert.That(slots.TryInsert(machine, "dlCryostasis", module, null), Is.True);
            Assert.That(output.CanReact, Is.False);

            // Actual harvest fill, not a manually constructed inert solution.
            var plant = e.SpawnEntity("DLBumanPlants", map.GridCoords);
            e.System<BotanySystem>().SpawnGrownProduct(plant, "DLBumanPlants", "DLFoodBuman",
                map.GridCoords, Vector2.Zero);
            var fruit = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == "DLBumanPlants");
            Assert.That(solutions.TryGetSolution(fruit.Owner, fruit.TargetSolution, out _, out var harvested), Is.True);
            var bumanin = new ReagentId("DLBumanin", null);
            var honk = new ReagentId("BananaHonk", null);
            Assert.That(harvested!.CanReact, Is.False);
            var bumaninAmount = harvested.GetReagentQuantity(bumanin);
            var honkAmount = harvested.GetReagentQuantity(honk);
            Assert.That(bumaninAmount, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(honkAmount, Is.GreaterThan(FixedPoint2.Zero));

            // Real industrial grinder chemistry path, with the cryostasis slot occupied.
            e.System<MaterialReclaimerSystem>().Reclaim(machine, fruit.Owner);
            Assert.That(e.IsQueuedForDeletion(fruit.Owner), Is.True);
            Assert.That(output.CanReact, Is.False);
            Assert.That(output.GetReagentQuantity(bumanin), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(output.GetReagentQuantity(honk), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(output.GetReagentQuantity(bumanin), Is.LessThanOrEqualTo(bumaninAmount));
            Assert.That(output.GetReagentQuantity(honk), Is.LessThanOrEqualTo(honkAmount));
        });
        await pair.CleanReturnAsync();
    }
}
