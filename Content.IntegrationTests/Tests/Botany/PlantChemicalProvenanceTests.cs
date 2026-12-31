using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantChemicalProvenanceTests
{
    // Same native reagent, a visibly different dose: prove that the donor wins
    // the random comparison, instead of passing only because the recipient won.
    [TestPrototypes]
    private const string StrongWheat = @"
- type: entity
  id: DLTestStrongFlourWheat
  parent: WheatPlants
  components:
  - type: PlantChemicals
    chemicals:
      Flour:
        min: 7
        max: 22
        potencyDivisor: 11
";

    [Test]
    public async Task RepeatedPollinationChangesTheDoseNotTheOriginOnTheRecipient()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            pair.Server.ResolveDependency<IRobustRandom>().SetSeed(413393);
            var trays = e.System<PlantTraySystem>();
            var mutations = e.System<PlantMutationSystem>();
            var tomatoTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var wheatTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var wheat = e.SpawnEntity("WheatPlants", map.GridCoords);
            var strong = e.SpawnEntity("DLTestStrongFlourWheat", map.GridCoords);
            var tomato = e.SpawnEntity("TomatoPlants", map.GridCoords);
            trays.PlantingPlantInTray(tomatoTray, tomato);
            trays.PlantingPlantInTray(wheatTray, wheat);

            PlantChemQuantity PollinateUntil(EntityUid donor, string species, EntityUid recipient, int expectedMin)
            {
                for (var attempt = 0; attempt < 64; attempt++)
                {
                    var pollinate = new PlantCrossPollinateEvent(donor, new EntProtoId(species));
                    e.EventBus.RaiseLocalEvent(recipient, ref pollinate);
                    var chemicals = e.GetComponent<PlantChemicalsComponent>(recipient).Chemicals;
                    if (chemicals.TryGetValue("Flour", out var q)
                        && q.Min == FixedPoint2.New(expectedMin))
                        return q;
                }

                throw new AssertionException("Donor dose was never selected.");
            }

            // Wheat -> tomato introduces flour; a second pollen sample changes
            // that existing flour's dose, but it is still acquired on the tomato.
            Assert.That(PollinateUntil(wheat, "WheatPlants", tomato, 5).Inherent, Is.False);
            var acquired = PollinateUntil(strong, "DLTestStrongFlourWheat", tomato, 7);
            Assert.That(acquired.Inherent, Is.False);
            Assert.That(acquired.PotencyDivisor, Is.EqualTo(11f));

            // Reverse direction: the same acquired dose is applied to an
            // already native wheat reagent, which must stay native on wheat.
            var native = PollinateUntil(tomato, "TomatoPlants", wheat, 7);
            Assert.That(native.Inherent, Is.True);

            mutations.SpeciesChange(tomato, "BlueTomatoPlants");
            var blue = e.GetComponent<PlantTrayComponent>(tomatoTray).PlantEntity!.Value;
            Assert.That(e.GetComponent<PlantChemicalsComponent>(blue).Chemicals["Flour"], Is.EqualTo(acquired));
            mutations.SpeciesChange(wheat, "MeatWheatPlants");
            var meat = e.GetComponent<PlantTrayComponent>(wheatTray).PlantEntity!.Value;
            var meatChemicals = e.GetComponent<PlantChemicalsComponent>(meat).Chemicals;
            Assert.That(meatChemicals.ContainsKey("Flour"), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
