using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client.Botany.UI;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Server.Research.Systems;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Lathe;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorExpertPlayerTests : InteractionTest
{
    [Test]
    public async Task PaidPrintedSelectorPlansRealMapAndGrowsInheritedSpecialization()
    {
        // A lab with earned research points and supplied electrical power is a
        // prerequisite fixture. The research is PAID; the device is not spawned.
        var fab = await SpawnTarget("ServiceTechFab");
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(fab);
            var server = SEntMan.SpawnEntity("ResearchAndDevelopmentServer", SEntMan.GetCoordinates(TargetCoords));
            var console = SEntMan.SpawnEntity("ComputerResearchAndDevelopment", SEntMan.GetCoordinates(TargetCoords));
            foreach (var e in new[] { uid, server, console })
            {
                var power = SEntMan.GetComponent<ApcPowerReceiverComponent>(e);
                power.NeedsPower = false;
                power.Powered = true;
            }
            var rnd = SEntMan.System<ResearchSystem>();
            rnd.RegisterClient(uid, server);
            rnd.RegisterClient(console, server);
            var parts = ProtoMan.Index<TechnologyPrototype>("BasicParts");
            var hydro = ProtoMan.Index<TechnologyPrototype>("Hydroponics");
            rnd.ModifyServerPoints(server, parts.Cost + hydro.Cost);
            Assert.That(rnd.UnlockTechnology(console, parts, SPlayer), Is.True);
            Assert.That(rnd.UnlockTechnology(console, hydro, SPlayer), Is.True);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(server).Points, Is.Zero);
            TestContext.Progress.WriteLine($"Paid research: {parts.Cost + hydro.Cost} RP.");
        });
        // Insert ordinary supply stacks, including the actual crystal.
        Target = fab;
        await InteractUsing("SheetGlass", 3);
        await InteractUsing("SheetSteel", 3);
        await InteractUsing("SheetPlastic", 1);
        await InteractUsing("IngotGold", 1);
        await InteractUsing("MaterialBluespace1", 1);
        await Activate(fab);
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<LatheUpdateState>(ToClient(fab), LatheUiKey.Key, out var state), Is.True);
            Assert.That(state!.Recipes.Any(x => x.Id == "PlantSelector"), Is.True);
        });
        await SendBui(LatheUiKey.Key, new LatheQueueRecipeMessage("PlantSelector", 1));
        await RunSeconds(30);
        NetEntity selector = default;
        await Server.WaitAssertion(() =>
        {
            var printed = SEntMan.EntityQuery<PlantSelectorModuleComponent>().Single();
            selector = SEntMan.GetNetEntity(printed.Owner);
        });
        await CloseBui(LatheUiKey.Key);
        // Deposit the four normal 30-unit bottles from a real starter allotment.
        for (var i = 0; i < 4; i++)
        {
            await PlaceInHands("UnstableMutagenChemistryBottle", enableToggleable: false);
            await ClientUse(selector);
            await Drop();
        }
        await AssertBalance(selector, 12000);

        var seed = await SpawnTarget("TomatoSeeds");
        await ClientUse(selector);
        await ClientUse(seed);
        await RunTicks(12);
        SelectorGenomeMapControl control = default!;
        SelectorWindowModel model = default!;
        Vector2 click = default;
        string chosen = string.Empty;
        string[] expected = [];
        BigInteger cost = 0;
        decimal oldRate = 0, newRate = 0;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(selector), PlantSelectorUiKey.Key,
                out var state), Is.True);
            Assert.That(state!.AvailableMutagen, Is.EqualTo("120"));
            var map = state.ToMap();
            var owned = new HashSet<string>(state.Owned);
            var baseline = new GameGenomeBaseline(state.SpeciesId, state.NameLocId, state.Baseline.ToStats(),
                state.Recipe?.Select(x => x.ToRecipe()).ToArray());
            decimal Score(GameGenomeForecast f) => (SelectorForecastInsights.ExpectedFruitPerMinute(f.Projected) ?? 0m)
                * (f.ProjectedFoodTotal ?? 0m);
            var before = GameGenomeAdapter.Forecast(baseline, map, LearnedGenome.ForMap(map, owned), state.PriorHarvests);
            oldRate = Score(before);
            // A player looks for a useful food-production specialization within
            // the actual starter budget, keeping a repeat, seed-bearing plant.
            // No map injection or preordained route is used.
            var candidates = map.Nodes.Where(n => n.Kind is NodeKind.Minor or NodeKind.Major or NodeKind.Keystone)
                .Select(n => (Node: n, Quote: GenomePurchase.QuotePath(map, owned, map.Nodes.Select(x => x.Id), n.Id, 120)))
                .Where(x => x.Quote.Accepted)
                .Where(x => !SelectorForecastInsights.IsSeedExtractionBlocked(state.Baseline.Seedless, map, x.Quote.NewOwned))
                .Select(x => (x.Node, x.Quote, Forecast: GameGenomeAdapter.Forecast(baseline, map,
                    LearnedGenome.ForMap(map, owned.Concat(x.Quote.NewOwned)), state.PriorHarvests)))
                .Where(x => x.Forecast.Projected.HarvestMode == HarvestType.Repeat)
                .OrderByDescending(x => Score(x.Forecast)).ThenBy(x => x.Quote.Cost).ToArray();
            Assert.That(candidates, Is.Not.Empty);
            var best = candidates[0];
            chosen = best.Node.Id;
            expected = best.Quote.Steps.Select(n => n.NodeId).ToArray();
            cost = best.Quote.Cost; newRate = Score(best.Forecast);
            // A pathological random graph is valuable evidence rather than
            // grounds for injecting superior gene values or retrying seeds.
            TestContext.Progress.WriteLine($"Map {state.RoundSeed}/{state.SpeciesId}: {best.Node.PropertyId}, " +
                $"path {string.Join(",", expected)}, cost {cost}, projected food/min {oldRate:F2} -> {newRate:F2}.");
            var window = GetWindow<PlantSelectorWindow>();
            control = GetControlFromField<SelectorGenomeMapControl>("_map", window);
            model = (SelectorWindowModel)typeof(PlantSelectorWindow)
                .GetField("_model", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            control.ResetView();
            var node = state.Nodes.Single(n => n.Id == chosen);
            click = (Vector2)typeof(SelectorGenomeMapControl).GetMethod("Screen", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(control, [SelectorGenomeMapControl.FromPolar(node.AngleTenths, node.Radius)])!;
            Assert.That(control.PixelWidth, Is.Positive);
            Assert.That(control.PixelHeight, Is.Positive);
        });
        // Actual native GUI key down/up on the visible node, not a bespoke test
        // API, local model mutation or crafted SelectorPlanMessage.
        foreach (var input in new[] { BoundKeyState.Down, BoundKeyState.Up })
        {
            var screen = new ScreenCoordinates(control.GlobalPixelPosition + click, control.Window?.Id ?? default);
            await Client.DoGuiEvent(control, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                input, screen, false, click / control.UIScale, click));
            await RunTicks(1);
        }
        await Client.WaitAssertion(() =>
        {
            Assert.That(control.HoveredNode, Is.EqualTo(chosen));
            Assert.That(model.Plan, Is.EqualTo(expected));
            Assert.That(model.PlanQuote()!.Cost, Is.EqualTo(cost));
        });
        await ClickControl<PlantSelectorWindow, Button>("_study");
        await RunTicks(20);
        await AssertBalance(selector, 12000 - (int)cost * 100);
        string[] OwnedNodes(EntityUid entity) => SEntMan.GetComponent<PlantSelectorStateComponent>(entity).OwnedNodes.ToArray();
        await Server.WaitAssertion(() =>
        {
            var packet = SEntMan.GetComponent<SeedComponent>(ToServer(seed));
            Assert.That(OwnedNodes(packet.PlantData!.Value), Is.EquivalentTo(expected.Append("root")));
        });
        Target = selector;
        await CloseBui(PlantSelectorUiKey.Key);
        await Drop();

        var tray = await SpawnTarget("hydroponicsTray");
        await Server.WaitPost(() => SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner));
        await ClientUse(seed);
        await ClientUse(tray);
        NetEntity plant = default;
        int yield = 0;
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.GetComponent<PlantTrayComponent>(ToServer(tray)).PlantEntity!.Value;
            plant = SEntMan.GetNetEntity(uid);
            Assert.That(OwnedNodes(uid), Is.EquivalentTo(expected.Append("root")));
            Assert.That(SEntMan.System<PlantSelectorEffectiveStatsSystem>().TryGetStats(uid, new EntProtoId("TomatoPlants"), out var stats), Is.True);
            yield = stats.Yield;
            Assert.That(SEntMan.GetComponent<PlantHolderComponent>(uid).Age, Is.LessThanOrEqualTo(2));
        });
        var start = STiming.CurTime;
        var ready = false;
        while ((STiming.CurTime - start).TotalSeconds < 540)
        {
            await Server.WaitAssertion(() =>
            {
                var holder = SEntMan.GetComponent<PlantHolderComponent>(ToServer(plant));
                Assert.That(holder.Health, Is.Positive);
                ready = holder.ReadyForHarvest;
            });
            if (ready)
                break;
            await RunSeconds(15);
        }
        Assert.That(ready, Is.True, "An improved seed must still mature naturally.");
        await ClientUse(plant);
        NetEntity fruit = default;
        await Server.WaitAssertion(() =>
        {
            var fruits = SEntMan.EntityQuery<ProduceComponent>().Where(p => p.PlantProtoId?.Id == "TomatoPlants").ToArray();
            Assert.That(fruits.Length, Is.EqualTo(yield));
            var harvested = fruits[0];
            fruit = SEntMan.GetNetEntity(harvested.Owner);
            Assert.That(OwnedNodes(harvested.PlantData!.Value), Is.EquivalentTo(expected.Append("root")));
            TestContext.Progress.WriteLine($"Natural learned crop: first ready {(STiming.CurTime - start).TotalSeconds:F1}s, {fruits.Length} fruits.");
        });

        var extractor = await SpawnTarget("SeedExtractor");
        await Server.WaitPost(() =>
        {
            var power = SEntMan.GetComponent<ApcPowerReceiverComponent>(ToServer(extractor));
            power.NeedsPower = false; power.Powered = true;
        });
        await ClientUse(fruit);
        await ClientUse(extractor);
        NetEntity offspring = default;
        await Server.WaitAssertion(() =>
        {
            var packets = SEntMan.EntityQuery<SeedComponent>().Where(s => s.PlantProtoId.Id == "TomatoPlants").ToArray();
            Assert.That(packets, Is.Not.Empty);
            Assert.That(packets.All(s => OwnedNodes(s.PlantData!.Value).ToHashSet().SetEquals(expected.Append("root"))), Is.True);
            offspring = SEntMan.GetNetEntity(packets[0].Owner);
        });
        var secondTray = await SpawnTarget("hydroponicsTray");
        await ClientUse(offspring);
        await ClientUse(secondTray);
        await Server.WaitAssertion(() =>
        {
            var child = SEntMan.GetComponent<PlantTrayComponent>(ToServer(secondTray)).PlantEntity!.Value;
            Assert.That(OwnedNodes(child), Is.EquivalentTo(expected.Append("root")));
            Assert.That(SEntMan.System<PlantSelectorEffectiveStatsSystem>().TryGetStats(child, new EntProtoId("TomatoPlants"), out var stats), Is.True);
            Assert.That(stats.Yield, Is.EqualTo(yield));
        });
    }

    private async Task AssertBalance(NetEntity module, int cents)
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(ToServer(module), out var stock), Is.True);
            Assert.That(stock, Is.EqualTo(new BigInteger(cents)));
        });
    }

    private async Task ClientUse(NetEntity target)
    {
        NetCoordinates coordinates = default;
        await Server.WaitAssertion(() =>
            coordinates = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(ToServer(target)).Coordinates));
        Target = target;
        await PressKey(EngineKeyFunctions.Use, coordinates: coordinates, cursorEntity: target);
        await RunTicks(5);
    }
}
