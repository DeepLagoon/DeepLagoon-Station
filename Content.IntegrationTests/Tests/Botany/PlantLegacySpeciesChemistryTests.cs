using System.Threading.Tasks;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantLegacySpeciesChemistryTests
{
    [TestCase("AmbrosiaDeusPlants", "Omnizine", "TomatoPlants")]
    [TestCase("SpacemansTrumpetPlants", "PolypyryliumOligomers", "TomatoPlants")]
    [TestCase("MimanaPlants", "MuteToxin", "DLBumanPlants")]
    [TestCase("DLBumanPlants", "DLBumanin", "TomatoPlants")]
    [TestCase("DLBumanPlants", "BananaHonk", "TomatoPlants")]
    [TestCase("ChillyPlants", "FrostOil", "TomatoPlants")]
    [TestCase("PyrottonPlants", "Phlogiston", "TomatoPlants")]
    [TestCase("AnomalyBerryPlants", "Artifexium", "TomatoPlants")]
    public async Task LegacyUniqueReagentsAreSpeciesBoundAndCannotBeSwabbed(string species, string unique, string targetSpecies)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var donor = e.SpawnEntity(species, map.GridCoords);
            var target = e.SpawnEntity(targetSpecies, map.GridCoords);
            var source = e.GetComponent<PlantChemicalsComponent>(donor);
            var destination = e.GetComponent<PlantChemicalsComponent>(target);
            Assert.That(source.Chemicals[unique].SpeciesOnly?.Id, Is.EqualTo(species));
            var sourceChemicals = source.Chemicals;
            if (sourceChemicals.TryGetValue("Nutriment", out var food))
                Assert.That(food.SpeciesOnly, Is.Null);
            var protectedBefore = destination.Chemicals.Where(entry => entry.Value.SpeciesOnly != null).ToDictionary();
            for (var i = 0; i < 16; i++)
            {
                var cross = new PlantCrossPollinateEvent(donor, new EntProtoId(species));
                e.EventBus.RaiseLocalEvent(target, ref cross);
                Assert.That(destination.Chemicals.Any(entry => entry.Key.Id == unique), Is.False);
                foreach (var (id, value) in protectedBefore)
                    Assert.That(destination.Chemicals[id], Is.EqualTo(value));
            }
        });
        await pair.CleanReturnAsync();
    }
}
