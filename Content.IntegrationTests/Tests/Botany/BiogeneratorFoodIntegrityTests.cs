using System;
using System.Threading.Tasks;
using Content.Server.Materials;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BiogeneratorFoodIntegrityTests
{
    [TestPrototypes]
    private const string FullGenerator = @"
- type: entity
  id: BotanyFullBiogenerator
  parent: Biogenerator
  components:
  - type: MaterialStorage
    storageLimit: 1
    storage:
      Biomass: 1
";

    [TestCase("fresh")]
    [TestCase("expired")]
    [TestCase("full")]
    public async Task MaterialCreditConsumesFreshProduceExactlyOnceAndOnlyWhenAccepted(string status)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var generator = e.SpawnEntity(status == "full" ? "BotanyFullBiogenerator" : "Biogenerator", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(generator).Powered = true;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var fruit = e.SpawnEntity("FoodTomato", map.GridCoords);
            var produce = e.GetComponent<ProduceComponent>(fruit);
            Assert.That(e.System<SharedSolutionContainerSystem>().TryGetSolution(fruit, produce.TargetSolution, out _, out var solution),
                Is.True);
            var expected = (int) solution!.GetTotalPrototypeQuantity("Nutriment").Float();
            Assert.That(expected, Is.GreaterThan(1));
            if (status == "expired")
            {
                var timer = e.GetComponent<FoodFreshnessTimerComponent>(fruit);
                timer.LastSample -= timer.Remaining + TimeSpan.FromSeconds(1);
            }

            var materials = e.System<MaterialStorageSystem>();
            var before = materials.GetMaterialAmount(generator, "Biomass");
            if (status == "full")
                Assert.That(before, Is.EqualTo(1));
            e.EventBus.RaiseLocalEvent(generator, new AfterInteractUsingEvent(user, fruit, generator, map.GridCoords, true));
            var amount = materials.GetMaterialAmount(generator, "Biomass");
            var accepted = status == "fresh";
            Assert.That(amount, Is.EqualTo(before + (accepted ? expected : 0)));
            Assert.That(e.IsQueuedForDeletion(fruit), Is.EqualTo(accepted));
            // A second interaction in the same tick cannot yield biomass from the
            // produce that has already been paid for, or consume an unavailable input.
            e.EventBus.RaiseLocalEvent(generator, new AfterInteractUsingEvent(user, fruit, generator, map.GridCoords, true));
            Assert.That(materials.GetMaterialAmount(generator, "Biomass"), Is.EqualTo(amount));
            Assert.That(e.IsQueuedForDeletion(fruit), Is.EqualTo(accepted));
        });
        await pair.CleanReturnAsync();
    }
}
