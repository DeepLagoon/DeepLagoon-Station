using System.Linq;
using System.Threading.Tasks;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSpeciesVariantTests
{
    [TestCase("BloodTomatoPlants", 10)]
    [TestCase("DLPoisonDeathNettlePlants", 20)]
    public async Task VariantIsBoundAndInherited(string id, int count)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var chemistry = e.System<PlantChemicalsSystem>();
            var cloning = e.System<BotanySnapshotSystem>();
            var species = new EntProtoId(id);
            var plant = e.SpawnEntity(id, map.GridCoords);
            var clone = e.SpawnEntity(id, map.GridCoords);
            chemistry.EnsureSpeciesVariant(plant, species);
            var comp = e.GetComponent<PlantChemicalsComponent>(plant);
            Assert.That(comp.VariantOptions.Count, Is.EqualTo(count));
            Assert.That(comp.SpeciesVariant, Is.Not.Null);
            var initial = comp.SpeciesVariant;
            Assert.That(comp.Chemicals.Count(x => x.Value.SpeciesOnly == species), Is.EqualTo(1));
            for (var i = 0; i < 50; i++)
                chemistry.EnsureSpeciesVariant(plant, species);
            Assert.That(comp.SpeciesVariant, Is.EqualTo(initial));
            cloning.CloneComponents(plant, clone, lifecycle: true, inheritSelectorState: true);
            chemistry.EnsureSpeciesVariant(clone, species);
            var copied = e.GetComponent<PlantChemicalsComponent>(clone);
            Assert.That(copied.SpeciesVariant, Is.EqualTo(initial));
            Assert.That(copied.Chemicals, Is.EquivalentTo(comp.Chemicals));
            var donor = e.SpawnEntity("TomatoPlants", map.GridCoords);
            var cross = new PlantCrossPollinateEvent(plant, species);
            e.EventBus.RaiseLocalEvent(donor, ref cross);
            Assert.That(e.GetComponent<PlantChemicalsComponent>(donor).Chemicals.Values
                .Any(q => q.SpeciesOnly == species), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
