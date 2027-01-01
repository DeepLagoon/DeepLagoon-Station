using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Materials;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Materials;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class IndustrialGrinderFoodIntegrityTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task ReclaimSettlesEachFreshHarvestOnlyOnce(bool expiresBeforeSettlement)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var machine = e.SpawnEntity("ReagentGrinderIndustrial", map.GridCoords);
            var module = e.SpawnEntity("DLGrinderCryostasisModule", map.GridCoords);
            Assert.That(e.System<ItemSlotsSystem>().TryInsert(machine, "dlCryostasis", module, null), Is.True);
            Assert.That(solutions.TryGetSolution(machine, "output", out _, out var output), Is.True);
            Assert.That(output!.CanReact, Is.False);
            var plant = e.SpawnEntity("DLBumanPlants", map.GridCoords);
            e.System<BotanySystem>().SpawnGrownProduct(plant, "DLBumanPlants", "DLFoodBuman",
                map.GridCoords, Vector2.Zero);
            var fruit = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == "DLBumanPlants");
            var timer = e.GetComponent<FoodFreshnessTimerComponent>(fruit.Owner);
            Assert.That(timer.Remaining, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(timer.Cold, Is.False);
            var counter = e.GetComponent<MaterialReclaimerComponent>(machine);
            var countBefore = counter.ItemsProcessed;
            var marker = new ReagentId("DLBumanin", null);
            Assert.That(output.GetReagentQuantity(marker), Is.EqualTo(FixedPoint2.Zero));

            if (expiresBeforeSettlement)
            {
                // Reach expiry just before the periodic conversion, while its reagent solution still exists.
                timer.LastSample -= timer.Remaining + TimeSpan.FromSeconds(1);
                Assert.That(e.System<FoodFreshnessSystem>().CanUseIngredient(fruit.Owner), Is.False);
            }

            var reclaimer = e.System<MaterialReclaimerSystem>();
            reclaimer.Reclaim(machine, fruit.Owner);
            var afterFirst = output.GetReagentQuantity(marker);
            if (expiresBeforeSettlement)
            {
                Assert.That(afterFirst, Is.EqualTo(FixedPoint2.Zero));
                Assert.That(counter.ItemsProcessed, Is.EqualTo(countBefore));
                // The normal expiry system, not the grinder, still owns conversion into waste.
                Assert.That(e.IsQueuedForDeletion(fruit.Owner), Is.False);
            }
            else
            {
                Assert.That(afterFirst, Is.GreaterThan(FixedPoint2.Zero));
                Assert.That(counter.ItemsProcessed, Is.EqualTo(countBefore + 1));
                Assert.That(e.IsQueuedForDeletion(fruit.Owner), Is.True);
                // Immediate calls occur before QueueDel removes the fruit's still-readable solution.
                reclaimer.Reclaim(machine, fruit.Owner);
                Assert.That(output.GetReagentQuantity(marker), Is.EqualTo(afterFirst));
                Assert.That(counter.ItemsProcessed, Is.EqualTo(countBefore + 1));
            }
        });
        await pair.CleanReturnAsync();
    }
}
