using System.Linq;
using System.Threading.Tasks;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantVariantTransitionPoolTests
{
    // One possible reagent per test table exercises the normal acquired-chemistry
    // path without depending on random swab outcomes.
    [TestPrototypes]
    private const string Pools = @"
- type: weightedRandomFillSolution
  id: DLTestVariantAmatoxin
  fills:
  - quantity: 1
    weight: 1
    reagents: [Amatoxin]
- type: weightedRandomFillSolution
  id: DLTestVariantPax
  fills:
  - quantity: 1
    weight: 1
    reagents: [Pax]
- type: weightedRandomFillSolution
  id: DLTestVariantSap
  fills:
  - quantity: 1
    weight: 1
    reagents: [Sap]
- type: weightedRandomFillSolution
  id: DLTestVariantSlime
  fills:
  - quantity: 1
    weight: 1
    reagents: [Slime]
- type: weightedRandomFillSolution
  id: DLTestVariantAsh
  fills:
  - quantity: 1
    weight: 1
    reagents: [Ash]
";

    [TestCase("DeathNettlePlants", "DLPoisonDeathNettlePlants", "DLTestVariantAmatoxin", "DLTestVariantPax", "Amatoxin", "Pax")]
    [TestCase("TomatoPlants", "BloodTomatoPlants", "DLTestVariantSap", "DLTestVariantSlime", "Sap", "Slime")]
    public async Task VariantPoolIsExclusiveAcrossSpeciesChangeAndSeedReplanting(string source, string destination,
        string tableA, string tableB, string reagentA, string reagentB)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var chemistry = e.System<PlantChemicalsSystem>();
            var botany = e.System<BotanySystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity(source, map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            chemistry.AddWasteChemical(plant, [tableA]);
            chemistry.AddWasteChemical(plant, [tableB]);
            chemistry.AddWasteChemical(plant, ["DLTestVariantAsh"]);
            var acquired = e.GetComponent<PlantChemicalsComponent>(plant).Chemicals;
            Assert.That(acquired.Any(entry => entry.Key.Id == reagentA && !entry.Value.Inherent), Is.True);
            Assert.That(acquired.Any(entry => entry.Key.Id == reagentB && !entry.Value.Inherent), Is.True);

            e.System<PlantMutationSystem>().SpeciesChange(plant, destination);
            var transitioned = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(transitioned, Is.Not.EqualTo(plant));
            Assert.That(e.GetComponent<MetaDataComponent>(transitioned).EntityPrototype!.ID, Is.EqualTo(destination));
            var recipe = e.GetComponent<PlantChemicalsComponent>(transitioned);
            var pool = recipe.VariantOptions.Keys.ToHashSet();
            var active = recipe.Chemicals.Where(entry => pool.Contains(entry.Key)).ToArray();
            Assert.That(active, Has.Length.EqualTo(1));
            Assert.That(active[0].Key.Id, Is.EqualTo(recipe.SpeciesVariant));
            Assert.That(active[0].Value.SpeciesOnly?.Id, Is.EqualTo(destination));
            Assert.That(recipe.Chemicals.Any(entry => entry.Key.Id == "Ash" && !entry.Value.Inherent), Is.True);

            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var seed = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(transitioned), destination,
                transitioned, map.GridCoords, user);
            var otherTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var seedEvent = new PlantingSeedAttemptEvent((seed, e.GetComponent<SeedComponent>(seed)), user);
            e.EventBus.RaiseLocalEvent(otherTray, ref seedEvent);
            var replanted = e.GetComponent<PlantTrayComponent>(otherTray).PlantEntity!.Value;
            var copy = e.GetComponent<PlantChemicalsComponent>(replanted);
            Assert.That(copy.SpeciesVariant, Is.EqualTo(recipe.SpeciesVariant));
            Assert.That(copy.Chemicals, Is.EquivalentTo(recipe.Chemicals));
        });
        await pair.CleanReturnAsync();
    }
}
