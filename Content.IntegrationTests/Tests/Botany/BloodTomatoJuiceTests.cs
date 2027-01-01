using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BloodTomatoJuiceTests
{
    [TestPrototypes]
    private const string ImmediateGrinder = @"
- type: entity
  id: BloodTomatoImmediateGrinder
  parent: KitchenReagentGrinder
  components:
  - type: ReagentGrinder
    workTime: 0
";

    [TestCase("Ichor", false)]
    [TestCase("Ichor", true)]
    [TestCase("Blood", false)]
    public async Task JuicingReturnsOnlyTheActualLineageAndMeasuredAmount(string reagent, bool drained)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            EntityUid fruit;
            if (reagent == "Blood")
            {
                // A stock fruit from loot, without a generated plant snapshot.
                fruit = e.SpawnEntity("FoodBloodTomato", map.GridCoords);
                Assert.That(e.GetComponent<ProduceComponent>(fruit).PlantData, Is.Null);
            }
            else
            {
                // Obtain a real Ichor lineage via the production random binding;
                // do not edit the species template or manually construct its harvest.
                pair.Server.ResolveDependency<IRobustRandom>().SetSeed(290451);
                var chemistry = e.System<PlantChemicalsSystem>();
                EntityUid? donor = null;
                for (var i = 0; i < 128; i++)
                {
                    var candidate = e.SpawnEntity("BloodTomatoPlants", map.GridCoords);
                    chemistry.EnsureSpeciesVariant(candidate, new EntProtoId("BloodTomatoPlants"));
                    if (e.GetComponent<PlantChemicalsComponent>(candidate).SpeciesVariant == reagent)
                    {
                        donor = candidate;
                        break;
                    }
                    e.DeleteEntity(candidate);
                }

                Assert.That(donor, Is.Not.Null);
                e.System<BotanySystem>().SpawnGrownProduct(donor!.Value, "BloodTomatoPlants",
                    "FoodBloodTomato", map.GridCoords, Vector2.Zero);
                fruit = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == "BloodTomatoPlants").Owner;
            }
            var produce = e.GetComponent<ProduceComponent>(fruit);
            Assert.That(solutions.TryGetSolution(fruit, produce.TargetSolution, out var sourceEntity, out var source), Is.True);
            var expectedId = new ReagentId(reagent, null);
            var initial = source!.GetReagentQuantity(expectedId);
            Assert.That(initial, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(source!.RemoveReagent(expectedId, drained ? initial : initial / 2),
                Is.GreaterThan(FixedPoint2.Zero));
            var expected = source.GetReagentQuantity(expectedId);
            if (reagent != "Blood")
                source.AddReagent("Blood", FixedPoint2.New(1)); // unrelated injection is not the selected variant
            solutions.UpdateChemicals(sourceEntity!.Value);

            var grinder = e.SpawnEntity("BloodTomatoImmediateGrinder", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(grinder).Powered = true;
            var slots = e.System<ItemSlotsSystem>();
            var beaker = slots.GetItemOrNull(grinder, SharedReagentGrinder.BeakerSlotId);
            if (beaker is null)
            {
                beaker = e.SpawnEntity("Beaker", map.GridCoords);
                Assert.That(slots.TryInsert(grinder, SharedReagentGrinder.BeakerSlotId, beaker.Value, null), Is.True);
            }
            var chamber = e.System<SharedContainerSystem>().EnsureContainer<Container>(grinder, SharedReagentGrinder.InputContainerId);
            Assert.That(e.System<SharedContainerSystem>().Insert(fruit, chamber), Is.True);
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Juice));
            Assert.That(e.HasComponent<ActiveReagentGrinderComponent>(grinder), Is.EqualTo(!drained));
            e.System<ReagentGrinderSystem>().Update(0);

            Assert.That(e.IsQueuedForDeletion(fruit), Is.EqualTo(!drained));
            Assert.That(solutions.TryGetFitsInDispenser(beaker.Value, out _, out var output), Is.True);
            Assert.That(output!.GetReagentQuantity(expectedId), Is.EqualTo(expected));
            Assert.That(output.Volume, Is.EqualTo(expected));
            // No second output while the fruit still awaits deferred deletion.
            e.EventBus.RaiseLocalEvent(grinder, new ReagentGrinderStartMessage(GrinderProgram.Juice));
            e.System<ReagentGrinderSystem>().Update(0);
            Assert.That(output.Volume, Is.EqualTo(expected));
        });
        await pair.CleanReturnAsync();
    }
}
