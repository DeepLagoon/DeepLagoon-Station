using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorStateTests
{
    [Test]
    public async Task SeedPacketAndPlantingCopySelectionWithoutSharing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var selector = e.System<PlantSelectorStateSystem>();
            var donor = e.SpawnEntity("AloePlants", map.GridCoords);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var data = e.GetComponent<PlantDataComponent>(donor);
            var original = selector.BindToMap(donor, "round1", "AloePlants");
            original.OwnedNodes.Add("minor-1");

            EntityUid NewPacket()
            {
                var packet = botany.SpawnSeedPacket(data, "AloePlants", donor, map.GridCoords, user);
                return packet;
            }

            var first = NewPacket();
            var second = NewPacket();
            var a = e.GetComponent<SeedComponent>(first).PlantData!.Value;
            var b = e.GetComponent<SeedComponent>(second).PlantData!.Value;
            var clone = e.GetComponent<PlantSelectorStateComponent>(a);
            clone.OwnedNodes.Add("major-1");
            Assert.That(original.OwnedNodes, Is.EquivalentTo(new[] { "root", "minor-1" }));
            Assert.That(e.GetComponent<PlantSelectorStateComponent>(b).OwnedNodes, Is.EquivalentTo(original.OwnedNodes));

            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plantEvent = new PlantingSeedAttemptEvent((first, e.GetComponent<SeedComponent>(first)), user);
            e.EventBus.RaiseLocalEvent(tray, ref plantEvent);
            var grown = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(e.IsQueuedForDeletion(first), Is.True);
            var grownState = e.GetComponent<PlantSelectorStateComponent>(grown);
            Assert.That(grownState.OwnedNodes, Is.EquivalentTo(clone.OwnedNodes));
            grownState.OwnedNodes.Add("minor-2");
            Assert.That(clone.OwnedNodes, Does.Not.Contain("minor-2"));
            Assert.That(grownState.RoundSeed, Is.EqualTo("round1"));
            Assert.That(grownState.SpeciesId, Is.EqualTo("AloePlants"));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PollenAndOrdinarySeedEditingDoNotTransferSelection()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var donor = e.SpawnEntity("AloePlants", map.GridCoords);
            var recipient = e.SpawnEntity("AloePlants", map.GridCoords);
            var selector = e.System<PlantSelectorStateSystem>();
            selector.BindToMap(donor, "round1", "AloePlants").OwnedNodes.Add("minor-1");
            var recipientState = selector.BindToMap(recipient, "round1", "AloePlants");
            recipientState.OwnedNodes.Add("minor-2");

            var pollen = botany.ClonePlantSnapshotData(donor, inheritSelectorState: false)!.Value;
            Assert.That(e.HasComponent<PlantComponent>(pollen), Is.True);
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(pollen), Is.False);
            e.System<PlantMutationSystem>().CrossMutations(pollen, "AloePlants", recipient);
            Assert.That(recipientState.OwnedNodes, Is.EquivalentTo(new[] { "root", "minor-2" }));

            var seed = e.SpawnEntity("AloeSeeds", map.GridCoords);
            var editable = botany.EnsureEditableSeedSnapshot((seed, e.GetComponent<SeedComponent>(seed)))!.Value;
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(editable), Is.False);
            var seedState = selector.BindToMap(editable, "round1", "AloePlants");
            seedState.OwnedNodes.Add("minor-3");
            Assert.That(botany.EnsureEditableSeedSnapshot((seed, e.GetComponent<SeedComponent>(seed))), Is.EqualTo(editable));
            Assert.That(seedState.OwnedNodes, Is.EquivalentTo(new[] { "root", "minor-3" }));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SpeciesChangeAndNewRoundResetOldSelection()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var selector = e.System<PlantSelectorStateSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("TomatoPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var original = selector.BindToMap(plant, "round1", "TomatoPlants");
            original.OwnedNodes.Add("minor-1");
            original.HarvestSingleOverride = true;

            e.System<PlantMutationSystem>().SpeciesChange(plant, "BlueTomatoPlants");
            var replacement = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(replacement, Is.Not.EqualTo(plant));
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(replacement), Is.False);
            var next = selector.BindToMap(replacement, "round1", "BlueTomatoPlants");
            Assert.That(next.OwnedNodes, Is.EquivalentTo(new[] { "root" }));
            next.OwnedNodes.Add("minor-1");
            next.HarvestSingleOverride = true;
            var reset = selector.BindToMap(replacement, "round2", "BlueTomatoPlants");
            Assert.That(reset.OwnedNodes, Is.EquivalentTo(new[] { "root" }));
            Assert.That(reset.HarvestSingleOverride, Is.Null);
        });
        await pair.CleanReturnAsync();
    }
}
