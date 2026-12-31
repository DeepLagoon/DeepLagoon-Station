#nullable enable annotations

using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class SelectorUniqueEcsTests
{
    // Test-world fixtures. Water and Sugar stand in for distinct registered prototypes only.
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          parent: AloePlants
          id: SelectorUniqueTestPlant
        - type: selectorUniqueRule
          id: SelectorUniqueTestRule
          species: SelectorUniqueTestPlant
          property: selfharvest
          costCents:
            Water: 17
            Sugar: 29
        """;

    [Test]
    public async Task ExactSolutionAndLivingSpecimenCommitTogether()
    {
        await using var pair = await PoolManager.GetServerClient();
        var grid = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", grid.GridCoords);
            var plant = e.SpawnEntity("SelectorUniqueTestPlant", grid.GridCoords);
            var module = e.SpawnEntity("PlantSelector", grid.GridCoords);
            var actor = e.SpawnEntity("MobHuman", grid.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            e.GetComponent<PlantHolderComponent>(plant).NextUpdate = TimeSpan.MaxValue;
            var purchase = e.System<PlantSelectorPurchaseSystem>();
            var atomic = e.System<PlantSelectorAtomicPurchaseSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.EnsureSolution(module, "selectorUniqueResources", out var stock, FixedPoint2.New(2)), Is.True);
            stock!.AddReagent("Water", FixedPoint2.FromCents(17));
            Assert.That(purchase.TryReadView(plant, out var view, out _), Is.True);
            var map = view!.Map;
            var leaf = map.Nodes.Single(n => n.PropertyId == "selfharvest");
            var state = e.EnsureComponent<PlantSelectorStateComponent>(plant);
            state.SpeciesId = map.SpeciesId;
            state.RoundSeed = map.RoundSeed;
            state.OwnedNodes = map.Nodes.Where(n => n.Kind is not (NodeKind.Unique or NodeKind.Transition))
                .Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            Assert.That(purchase.TryReadView(plant, out view, out _), Is.True);
            var context = new SelectorPaymentContext(actor, module, module, plant, module);
            var request = new SelectorPurchaseRequest(view!.Identity, [leaf.Id], null);
            SelectorUniqueTicket? Issue() => atomic.QuoteUnique(context, request, bound => bound == context);
            Assert.That(Issue(), Is.Null);
            Assert.That(stock.Volume.Value, Is.EqualTo(17));
            stock.AddReagent("Sugar", FixedPoint2.FromCents(29));
            var ticket = Issue()!;
            stock.RemoveReagent("Water", FixedPoint2.FromCents(1));
            var stages = e.System<PlantSelectorTransitionSystem>();
            SelectorAtomicStatus Run(SelectorUniqueTicket t) => atomic.ExecuteUnique(t, bound => bound == context, stages);
            Assert.That(Run(ticket), Is.EqualTo(SelectorAtomicStatus.PaymentUnavailable));
            Assert.That(state.OwnedNodes.Contains(leaf.Id), Is.False);
            Assert.That(stock.GetTotalPrototypeQuantity("Sugar").Value, Is.EqualTo(29));
            stock.AddReagent("Water", FixedPoint2.FromCents(1));
            ticket = Issue()!;
            Assert.That(Run(ticket), Is.EqualTo(SelectorAtomicStatus.Committed));
            Assert.That(Run(ticket), Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
            Assert.That(state.OwnedNodes.Contains(leaf.Id), Is.True);
            Assert.That(state.HarvestModeOverride, Is.EqualTo(HarvestType.SelfHarvest));
            Assert.That(solutions.TryGetSolution(module, "selectorUniqueResources", out _, out var paid), Is.True);
            Assert.That(paid!.Volume.Value, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
