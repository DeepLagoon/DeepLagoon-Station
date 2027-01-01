using System;
using System.Linq;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Server.Research.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanicalResearchProjectTests
{
    [Test]
    public async Task OnlyDistinctRealGrownSamplesFundTheEarlyTechnologyOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var server = e.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(server).Powered = true;
            var projects = e.System<BotanicalResearchSystem>();
            var research = e.System<ResearchSystem>();
            var power = e.GetComponent<ApcPowerReceiverComponent>(server);
            var database = e.GetComponent<ResearchServerComponent>(server);
            var hydro = pair.Server.ProtoMan.Index<BotanicalResearchProjectPrototype>("DLHydroponicsSpecimens");
            var hydroTech = pair.Server.ProtoMan.Index<TechnologyPrototype>("Hydroponics");

            EntityUid Harvest(string species)
            {
                var plant = e.SpawnEntity(species, map.GridCoords);
                var existing = e.EntityQuery<ProduceComponent>().Select(p => p.Owner).ToHashSet();
                e.System<BotanySystem>().SpawnProduce(plant, map.GridCoords, 1);
                return e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == species && !existing.Contains(p.Owner)).Owner;
            }

            // Shop stock / seed packets cannot stand in for a harvested specimen.
            var stock = e.SpawnEntity("FoodChillyPepper", map.GridCoords);
            Assert.That(projects.TrySubmitSample(server, stock), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));
            Assert.That(e.IsQueuedForDeletion(stock), Is.False);
            var seed = e.SpawnEntity("ChillySeeds", map.GridCoords);
            Assert.That(projects.TrySubmitSample(server, seed), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));

            // A real but expired specimen is rejected even before it converts to waste.
            var expired = Harvest("ChillyPlants");
            var timer = e.GetComponent<FoodFreshnessTimerComponent>(expired);
            timer.LastSample -= TimeSpan.FromDays(1);
            Assert.That(projects.TrySubmitSample(server, expired), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));
            Assert.That(e.IsQueuedForDeletion(expired), Is.False);

            // Both are attainable without researching Hydroponics.
            var first = Harvest("ChillyPlants");
            Assert.That(e.HasComponent<GrownHarvestProductComponent>(first), Is.True);
            Assert.That(projects.TrySubmitSample(server, first), Is.EqualTo(BotanicalSubmissionResult.Accepted));
            Assert.That(e.IsQueuedForDeletion(first), Is.True);
            Assert.That(projects.TrySubmitSample(server, first), Is.Not.EqualTo(BotanicalSubmissionResult.Accepted));
            var duplicate = Harvest("ChillyPlants");
            Assert.That(projects.TrySubmitSample(server, duplicate), Is.EqualTo(BotanicalSubmissionResult.Duplicate));
            Assert.That(e.IsQueuedForDeletion(duplicate), Is.False);

            var drained = Harvest("BlueTomatoPlants");
            var actualProduce = e.GetComponent<ProduceComponent>(drained);
            var sol = e.System<SharedSolutionContainerSystem>();
            Assert.That(sol.TryGetSolution(drained, actualProduce.TargetSolution, out var solutionEntity, out var solution), Is.True);
            Assert.That(sol.RemoveReagent(solutionEntity!.Value, "SpaceLube", solution!.GetTotalPrototypeQuantity("SpaceLube")), Is.True);
            Assert.That(projects.TrySubmitSample(server, drained), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));
            Assert.That(e.IsQueuedForDeletion(drained), Is.False);

            var second = Harvest("BlueTomatoPlants");
            power.Powered = false;
            Assert.That(projects.TrySubmitSample(server, second), Is.EqualTo(BotanicalSubmissionResult.Unavailable));
            Assert.That(e.IsQueuedForDeletion(second), Is.False);
            power.Powered = true;
            Assert.That(projects.TrySubmitSample(server, second), Is.EqualTo(BotanicalSubmissionResult.Accepted));

            // Evidence doesn't mint or rebate points, and cannot bypass prerequisites.
            Assert.That(database.Points, Is.Zero);
            research.ModifyServerPoints(server, hydro.ReducedCost);
            Assert.That(projects.TryCompleteProject(server, hydro, user), Is.False);
            Assert.That(database.Points, Is.EqualTo(hydro.ReducedCost));
            research.AddTechnology(server, "BasicParts");
            research.ModifyServerPoints(server, -1);
            Assert.That(projects.TryCompleteProject(server, hydro, user), Is.False);
            Assert.That(research.IsTechnologyUnlocked(server, hydroTech), Is.False);
            research.ModifyServerPoints(server, 1);
            Assert.That(projects.TryCompleteProject(server, hydro, user), Is.True);
            Assert.That(database.Points, Is.Zero);
            Assert.That(research.IsTechnologyUnlocked(server, hydroTech), Is.True);
            Assert.That(projects.TryCompleteProject(server, hydro, user), Is.False);
            Assert.That(database.Points, Is.Zero);

            // A linked/mirrored knowledge database already owning the technology
            // cannot earn another discount or consume fresh samples for it.
            var copy = e.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(copy).Powered = true;
            research.Sync(copy, server);
            var replay = Harvest("BlueTomatoPlants");
            Assert.That(projects.TrySubmitSample(copy, replay), Is.EqualTo(BotanicalSubmissionResult.AlreadyKnown));
            Assert.That(e.IsQueuedForDeletion(replay), Is.False);
            Assert.That(projects.TryCompleteProject(copy, hydro, user), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MedicalProjectIsSeparateAndNormalResearchStillWorksWithoutAnySamples()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var player = e.SpawnEntity("MobHuman", map.GridCoords);
            var server = e.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(server).Powered = true;
            var research = e.System<ResearchSystem>();
            var projects = e.System<BotanicalResearchSystem>();
            var medicine = pair.Server.ProtoMan.Index<BotanicalResearchProjectPrototype>("DLIndustrialMedicineSpecimens");
            var tech = pair.Server.ProtoMan.Index<TechnologyPrototype>("IndustrialMedicine");
            research.AddTechnology(server, "BasicParts");
            research.AddTechnology(server, "AdvancedParts");
            foreach (var species in new[] { "AmbrosiaDeusPlants", "SpacemansTrumpetPlants", "DLHyperzineCoffeePlants" })
            {
                var plant = e.SpawnEntity(species, map.GridCoords);
                e.System<BotanySystem>().SpawnProduce(plant, map.GridCoords, 1);
                var specimen = e.EntityQuery<ProduceComponent>().Single(p => p.PlantProtoId?.Id == species);
                Assert.That(projects.TrySubmitSample(server, specimen.Owner), Is.EqualTo(BotanicalSubmissionResult.Accepted), species);
            }
            Assert.That(e.GetComponent<ResearchServerComponent>(server).Points, Is.Zero);
            research.ModifyServerPoints(server, medicine.ReducedCost);
            Assert.That(projects.TryCompleteProject(server, medicine, player), Is.True);
            Assert.That(research.IsTechnologyUnlocked(server, tech), Is.True);
            Assert.That(e.GetComponent<ResearchServerComponent>(server).Points, Is.Zero);

            var otherServer = e.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords);
            var console = e.SpawnEntity("ComputerResearchAndDevelopment", map.GridCoords);
            research.RegisterClient(console, otherServer);
            research.AddTechnology(otherServer, "BasicParts");
            research.AddTechnology(otherServer, "AdvancedParts");
            research.ModifyServerPoints(otherServer, tech.Cost);
            Assert.That(projects.TryCompleteProject(otherServer, medicine, player), Is.False);
            Assert.That(research.UnlockTechnology(console, tech, player), Is.True);
            Assert.That(research.IsTechnologyUnlocked(otherServer, tech), Is.True);
            Assert.That(e.GetComponent<ResearchServerComponent>(otherServer).Points, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
