using System.Threading.Tasks;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentSwabNativeTests : InteractionTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task OnlyMimanaPollenOnBananaYieldsBuman(bool reverse)
    {
        var swab = await PlaceInHands("DiseaseSwab", enableToggleable: false);
        var target = await SpawnTarget("hydroponicsTray");
        EntityUid donor = default, recipient = default;
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(TargetCoords);
            var donorTray = SEntMan.SpawnEntity("hydroponicsTray", coords);
            var trays = SEntMan.System<PlantTraySystem>();
            donor = SEntMan.SpawnEntity(reverse ? "BananaPlants" : "MimanaPlants", coords);
            recipient = SEntMan.SpawnEntity(reverse ? "MimanaPlants" : "BananaPlants", coords);
            trays.PlantingPlantInTray(donorTray, donor);
            trays.PlantingPlantInTray(ToServer(target), recipient);
            var swabUid = ToServer(swab);
            var harvest = new AfterInteractEvent(SPlayer, swabUid, donor, coords, true);
            SEntMan.EventBus.RaiseLocalEvent(swabUid, harvest);
        });
        // Wait for the real hand-held swab do-after, not an injected pollination result.
        await RunTicks(180);
        await Server.WaitAssertion(() =>
        {
            var swabUid = ToServer(swab);
            var stored = SEntMan.GetComponent<BotanySwabComponent>(swabUid);
            Assert.That(stored.PlantData, Is.Not.Null);
            Assert.That(stored.PlantProtoId?.Id, Is.EqualTo(reverse ? "BananaPlants" : "MimanaPlants"));
            var apply = new AfterInteractEvent(SPlayer, swabUid, recipient,
                SEntMan.GetCoordinates(TargetCoords), true);
            SEntMan.EventBus.RaiseLocalEvent(swabUid, apply);
        });
        await RunTicks(180);
        await Server.WaitAssertion(() =>
        {
            var swapped = SEntMan.GetComponent<BotanySwabComponent>(ToServer(swab));
            Assert.That(swapped.PlantProtoId?.Id, Is.EqualTo(reverse ? "MimanaPlants" : "BananaPlants"));
            var occupant = SEntMan.GetComponent<PlantTrayComponent>(ToServer(target)).PlantEntity!.Value;
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(occupant).EntityPrototype!.ID,
                Is.EqualTo(reverse ? "MimanaPlants" : "DLBumanPlants"));
            Assert.That(occupant == recipient, Is.EqualTo(reverse));
        });
    }
}
