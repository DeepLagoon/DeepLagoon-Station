using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentAnalyzerReadoutTests : InteractionTest
{
    [Test]
    public async Task ActiveScanUpdatesActualExperimentAndDoesNotTransferProgress()
    {
        var analyzer = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        var tray = await SpawnTarget("HydroponicsTrayEmpty");
        EntityUid plant = default;
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(TargetCoords);
            plant = SEntMan.SpawnAtPosition("TomatoPlants", coords);
            var trays = SEntMan.System<PlantTraySystem>();
            trays.AdjustWater(ToServer(tray), 100);
            trays.PlantingPlantInTray(ToServer(tray), plant);
            SEntMan.GetComponent<PlantHolderComponent>(plant).NextUpdate = TimeSpan.MaxValue;
        });

        async Task Scan(NetEntity target)
        {
            await Server.WaitAssertion(() =>
            {
                var scanner = ToServer(analyzer);
                var ev = new AfterInteractEvent(SPlayer, scanner, ToServer(target), SEntMan.GetCoordinates(TargetCoords), true);
                SEntMan.EventBus.RaiseLocalEvent(scanner, ev);
                Assert.That(ev.Handled, Is.True);
            });
            await RunTicks(36);
        }

        BotanyAnalyzerState Read()
        {
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var state), Is.True);
            return state!;
        }

        await Scan(tray);
        BotanyAnalyzerState before = default!;
        await Client.WaitAssertion(() =>
        {
            before = Read();
            var progress = before.Experiments.Single(x => x.Kind == PlantExperimentKind.Blood);
            Assert.That(progress.CompletedCount, Is.Zero);
            Assert.That(progress.RequiredCount, Is.EqualTo(100));
            Assert.That(progress.DurationSeconds, Is.EqualTo(300));
            Assert.That(progress.ConditionMet, Is.True);
            Assert.That(progress.Localize(), Does.Contain("100"));
        });

        await Server.WaitAssertion(() =>
        {
            var e = SEntMan;
            var t = ToServer(tray);
            var data = e.GetComponent<PlantTrayComponent>(t);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(t, data.SoilSolutionName, out var soil), Is.True);
            Assert.That(solutions.TryAddReagent(soil!.Value, "Blood", 7), Is.True);
            for (var i = 0; i < 7; i++)
                e.System<PlantTraySystem>().UpdateReagents(t);
        });
        await RunTicks(36);
        await Client.WaitAssertion(() =>
        {
            var now = Read();
            Assert.That(now.Experiments.Single(x => x.Kind == PlantExperimentKind.Blood).CompletedCount, Is.EqualTo(7));
            Assert.That(before.Matches(now), Is.False);
        });

        await Server.WaitAssertion(() =>
        {
            var e = SEntMan;
            var t = ToServer(tray);
            var trays = e.System<PlantTraySystem>();
            var data = e.GetComponent<PlantTrayComponent>(t);
            trays.AdjustNutrient(t, 6);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(t, data.SoilSolutionName, out var soil), Is.True);
            Assert.That(solutions.TryAddReagent(soil!.Value, "Blood", 1), Is.True);
            trays.UpdateReagents(t);
        });
        await RunTicks(36);
        await Client.WaitAssertion(() =>
        {
            var progress = Read().Experiments.Single(x => x.Kind == PlantExperimentKind.Blood);
            Assert.That(progress.CompletedCount, Is.Zero);
            Assert.That(progress.ElapsedSeconds, Is.Zero);
            Assert.That(progress.ConditionMet, Is.False);
        });

        var seed = await SpawnTarget("TomatoSeeds");
        await Scan(seed);
        await Client.WaitAssertion(() => Assert.That(Read().Experiments, Is.Empty,
            "An unplanted packet must never hold a live specimen's experiment progress."));
    }
}
