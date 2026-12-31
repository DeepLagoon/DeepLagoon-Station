using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Chemistry.EntitySystems;
using System.Linq;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantGeneticIntegrityTests
{
    [Test]
    public async Task TwoRejuvenationReagentsReturnOneLineagePacket()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("BloodTomatoPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var variant = e.GetComponent<PlantChemicalsComponent>(plant).SpeciesVariant;
            Assert.That(variant, Is.Not.Null);
            var before = e.EntityQuery<SeedComponent>().Select(x => x.Owner).ToHashSet();
            var data = e.GetComponent<PlantTrayComponent>(tray);
            Assert.That(solutions.TryGetSolution(tray, data.SoilSolutionName, out var soil), Is.True);
            Assert.That(solutions.TryAddReagent(soil!.Value, "Cryoxadone", 1), Is.True);
            Assert.That(solutions.TryAddReagent(soil.Value, "Necrosol", 1), Is.True);

            // Both stock medicines run the native rejuvenation effect. The first
            // consumes the young plant; the second must not get a second packet.
            trays.UpdateReagents(tray);
            Assert.That(e.IsQueuedForDeletion(plant), Is.True);
            Assert.That(e.System<BotanySystem>().TryRevertPlantToSeed(plant), Is.False);
            var packets = e.EntityQuery<SeedComponent>().Where(s => !before.Contains(s.Owner)).ToArray();
            Assert.That(packets, Has.Length.EqualTo(1));
            Assert.That(packets[0].PlantProtoId.Id, Is.EqualTo("BloodTomatoPlants"));
            Assert.That(e.GetComponent<PlantChemicalsComponent>(packets[0].PlantData!.Value).SpeciesVariant,
                Is.EqualTo(variant));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SupersededSpeciesSourceCannotReplaceItsSuccessorTwice()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var tomato = e.SpawnEntity("TomatoPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, tomato);
            var mutation = e.System<PlantMutationSystem>();
            mutation.SpeciesChange(tomato, "BloodTomatoPlants");
            var first = e.GetComponent<PlantTrayComponent>(tray).PlantEntity;
            Assert.That(first, Is.Not.Null.And.Not.EqualTo(tomato));
            Assert.That(e.IsQueuedForDeletion(tomato), Is.True);
            mutation.SpeciesChange(tomato, "BlueTomatoPlants");
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(first));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OneVariantPacketCannotPlantTwoTraysBeforeDeletion()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var trays = e.System<PlantTraySystem>();
            var donor = e.SpawnEntity("BloodTomatoPlants", map.GridCoords);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var sourceTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            trays.PlantingPlantInTray(sourceTray, donor);
            var lineage = e.GetComponent<PlantChemicalsComponent>(donor).SpeciesVariant;
            Assert.That(lineage, Is.Not.Null);
            var state = e.System<PlantSelectorStateSystem>().BindToMap(donor, "round1", "BloodTomatoPlants");
            state.OwnedNodes.Add("minor-1");

            var packet = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(donor), "BloodTomatoPlants",
                donor, map.GridCoords, user);
            var comp = e.GetComponent<SeedComponent>(packet);
            var firstTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var secondTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var first = new PlantingSeedAttemptEvent((packet, comp), user);
            e.EventBus.RaiseLocalEvent(firstTray, ref first);
            Assert.That(e.IsQueuedForDeletion(packet), Is.True);
            var plant = e.GetComponent<PlantTrayComponent>(firstTray).PlantEntity;
            Assert.That(plant, Is.Not.Null);
            Assert.That(e.GetComponent<PlantChemicalsComponent>(plant!.Value).SpeciesVariant, Is.EqualTo(lineage));
            Assert.That(e.GetComponent<PlantSelectorStateComponent>(plant.Value).OwnedNodes, Is.EquivalentTo(state.OwnedNodes));

            // End-of-tick deletion has not run. The same held seed must nevertheless be spent.
            var replay = new PlantingSeedAttemptEvent((packet, comp), user);
            e.EventBus.RaiseLocalEvent(secondTray, ref replay);
            Assert.That(e.GetComponent<PlantTrayComponent>(secondTray).PlantEntity, Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RemovedIntrinsicTraitRemainsAbsentAfterSeedAndSpeciesTransition()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var donor = e.SpawnEntity("TowercapPlants", map.GridCoords);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            // The documented Lignification mutation toggles this intrinsic component off.
            Assert.That(e.HasComponent<PlantTraitLigneousComponent>(donor), Is.True);
            e.RemoveComponent<PlantTraitLigneousComponent>(donor);
            var packet = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(donor), "TowercapPlants",
                donor, map.GridCoords, user);
            var seed = e.GetComponent<SeedComponent>(packet);
            Assert.That(botany.TryGetPlantComponent<PlantTraitLigneousComponent>(seed.PlantData, seed.PlantProtoId, out _),
                Is.False, "A full snapshot's absent trait is a real mutation, not missing data.");

            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var planting = new PlantingSeedAttemptEvent((packet, seed), user);
            e.EventBus.RaiseLocalEvent(tray, ref planting);
            var replanted = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(e.HasComponent<PlantTraitLigneousComponent>(replanted), Is.False);
            e.System<PlantMutationSystem>().SpeciesChange(replanted, "SteelcapPlants");
            var changed = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(changed, Is.Not.EqualTo(replanted));
            Assert.That(e.HasComponent<PlantTraitLigneousComponent>(changed), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PartialAnalyzerSnapshotDoesNotEraseUnmodifiedIntrinsicTraits()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var packet = e.SpawnEntity("TowercapSeeds", map.GridCoords);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var comp = e.GetComponent<SeedComponent>(packet);
            Assert.That(botany.EnsureEditableSeedSnapshot((packet, comp)), Is.Not.Null);
            Assert.That(botany.TryGetPlantComponent<PlantTraitLigneousComponent>(comp.PlantData, comp.PlantProtoId, out _),
                Is.True, "An analyzer-only snapshot must still use species defaults.");
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var planting = new PlantingSeedAttemptEvent((packet, comp), user);
            e.EventBus.RaiseLocalEvent(tray, ref planting);
            var plant = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(e.HasComponent<PlantTraitLigneousComponent>(plant), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
