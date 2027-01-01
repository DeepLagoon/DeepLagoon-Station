using System;
using System.Collections.Generic;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class SelectorUniqueGateTests
{
    [Test]
    public void DormancyPreventsEnvironmentDamageButKeepsViolation()
    {
        var native = new Content.Shared.Botany.Events.PlantOperationalStats(3, 10, 10, 3, false);
        var selected = native with { AppliedSelectorState = true, SleepWithoutWater = true };
        var heat = PlantAtmosphericSystem.StressAxis.Temperature;
        var pressure = PlantAtmosphericSystem.StressAxis.Pressure;
        foreach (var (reading, minimum, maximum, expectedLimit, axis, expectedDamage) in new[]
        {
            (282f, 283f, 303f, 283f, heat, 2f),
            (263f, 283f, 303f, 283f, heat, 2f + 4f * 18f / 38f),
            (100f, 283f, 303f, 283f, heat, 6f),
            (350f, 283f, 303f, 303f, heat, 6f),
            (125f, 81f, 121f, 121f, pressure, 2f),
            (41f, 81f, 121f, 81f, pressure, 4.25f),
            (0f, 81f, 121f, 81f, pressure, 6.5f),
            (400f, 81f, 121f, 121f, pressure, 6.5f),
            (500f, 81f, 121f, 121f, pressure, 6.5f),
        })
        {
            var normal = PlantAtmosphericSystem.EvaluateViolation(reading, minimum, maximum, 2f, native, axis);
            Assert.That(normal.Violation!.Value.Limit, Is.EqualTo(expectedLimit));
            Assert.That(normal.Damage, Is.EqualTo(expectedDamage).Within(.0001f));
            var sleeping = PlantAtmosphericSystem.EvaluateViolation(reading, minimum, maximum, 2f, selected, axis);
            Assert.That(sleeping.Violation!.Value.Limit, Is.EqualTo(expectedLimit));
            Assert.That(sleeping.Damage, Is.Zero);
            var unvalidated = PlantAtmosphericSystem.EvaluateViolation(reading, minimum, maximum, 2f,
                native with { SleepWithoutWater = true }, axis);
            Assert.That(unvalidated.Damage, Is.EqualTo(expectedDamage).Within(.0001f));
            var forced = PlantAtmosphericSystem.EvaluateViolation(reading, minimum, maximum, 2f, native, axis,
                scheduledCycle: false);
            Assert.That(forced.Damage, Is.EqualTo(2f));
        }

        var normalAir = PlantAtmosphericSystem.EvaluateViolation(101f, 81f, 121f, 2f, selected, pressure);
        Assert.That(normalAir.Violation, Is.Null);
        Assert.That(normalAir.Damage, Is.Zero);
    }
    [Test]
    public void SelectiveSynthesisConservesEachNativePotencyCurveAndDiscardsIdentity()
    {
        var entries = new Content.Shared.Botany.Selector.Effects.RecipeEntry[]
        {
            new("Stimulants", new() { Min=FixedPoint2.New(.5f), Max=FixedPoint2.New(2), PotencyDivisor=50 }, false),
            new("Nutriment", new() { Min=FixedPoint2.New(1), Max=FixedPoint2.New(3), PotencyDivisor=10 }, true),
            new("Ash", new() { Min=FixedPoint2.Zero, Max=FixedPoint2.New(4), PotencyDivisor=30 }, false),
        };
        Assert.That(Content.Shared.Botany.Selector.Effects.SelectiveSynthesisCurve.TryCreate(entries, "Stimulants", out var curve), Is.True);
        Assert.That(curve!.Selected, Is.EqualTo("Stimulants"));
        Assert.That(curve.Terms.Length, Is.EqualTo(3));
        Assert.That(curve.Min, Is.EqualTo(FixedPoint2.New(1.5f)));
        Assert.That(curve.Max, Is.EqualTo(FixedPoint2.New(9)));
        Assert.That(curve.Amount(0), Is.EqualTo(FixedPoint2.New(1.5f)));
        var consolidated = curve.ToQuantity("TestSpecies");
        var wire = Content.Shared.Botany.SelectorRecipeWire.FromRecipe(new("Stimulants", consolidated, false));
        Assert.That(wire.ToRecipe().Quantity.GetAmount(100f), Is.EqualTo(consolidated.GetAmount(100f)));
        Assert.That(consolidated.Inherent, Is.True);
        Assert.That(consolidated.SpeciesOnly!.Value.Id, Is.EqualTo("TestSpecies"));
        for (var i = 0; i <= 11000; i += 13)
        {
            var potency = i / 100f;
            var expected = entries.Aggregate(FixedPoint2.Zero, (sum, entry) => sum + entry.Quantity.GetAmount(potency));
            Assert.That(curve.Amount(potency), Is.EqualTo(expected), $"potency {potency}");
            Assert.That(consolidated.GetAmount(potency), Is.EqualTo(expected), $"consolidated potency {potency}");
        }
        Assert.That(Content.Shared.Botany.Selector.Effects.SelectiveSynthesisCurve.TryCreate(entries, "Ichor", out _), Is.False);
        Assert.That(Content.Shared.Botany.Selector.Effects.SelectiveSynthesisCurve.TryCreate([], "Stimulants", out _), Is.False);
        var duplicate = entries.Append(entries[0]).ToArray();
        Assert.That(Content.Shared.Botany.Selector.Effects.SelectiveSynthesisCurve.TryCreate(duplicate, "Stimulants", out _), Is.False);
        var invalid = entries.Append(new Content.Shared.Botany.Selector.Effects.RecipeEntry("Bad",
            new() { Min=FixedPoint2.New(2), Max=FixedPoint2.New(1), PotencyDivisor=10 }, false)).ToArray();
        Assert.That(Content.Shared.Botany.Selector.Effects.SelectiveSynthesisCurve.TryCreate(invalid, "Stimulants", out _), Is.False);
    }
    [Test]
    public void SynthesisRequiresThreeExactResourcesWithoutNeighbor()
    {
        const string species = "TomatoPlants";
        var rule = Rule();
        rule.Species = "*";
        rule.Property = "synthesis";
        rule.CostCents = new() { ["DLAurelin"] = 6000, ["DLFangsap"] = 6000, ["DLBumanin"] = 6000 };
        var round = new SelectorUniqueRound([rule], (_, _) => true, _ => true);
        var ordinary = GenomeMapGenerator.Generate("synthesis", species, [],
            Content.Shared.Botany.Selector.Effects.EffectCatalog.GeneratorProperties);
        var map = round.Map(ordinary);
        const string leaf = "unique-synthesis";
        Assert.That(map.Edges, Is.EqualTo(ordinary.Edges));
        var view = GenomePurchaseGate.TryCreateView(map, 4, 4, "synthesis", species,
            new HashSet<string> { "root" })!;
        var request = new SelectorPurchaseRequest(view.Identity, [leaf], null);
        var quote = round.Quote(view, request)!;
        Assert.That(quote.CostCents.Values, Is.EqualTo(new[] { 6000, 6000, 6000 }));
        var context = new SelectorPaymentContext(new(1), new(2), new(3), new(4), new(3));
        var source = new SolutionComponent();
        source.Solution.MaxVolume = FixedPoint2.New(180);
        source.Solution.AddReagent("DLAurelin", FixedPoint2.New(60));
        source.Solution.AddReagent("DLFangsap", FixedPoint2.New(60));
        source.Solution.AddReagent("DLBumanin", FixedPoint2.New(59));
        Assert.That(SelectorUniqueTicket.Issue(context, quote, source, () => true), Is.Null);
        source.Solution.AddReagent("DLBumanin", FixedPoint2.New(1));
        var ticket = SelectorUniqueTicket.Issue(context, quote, source, () => true)!;
        Assert.That(ticket.Execute(() => true, () => round.Quote(view, request),
            () => new Stage(true), () => SelectorUniqueDebit.Prepare(source, quote, () => true)),
            Is.EqualTo(SelectorAtomicStatus.Committed));
        Assert.That(source.Solution.Volume, Is.EqualTo(FixedPoint2.Zero));
        rule.CostCents.Remove("DLBumanin");
        var bad = new SelectorUniqueRound([rule], (_, _) => true, _ => true);
        Assert.That(bad.Map(ordinary).Nodes.Any(node => node.Id == leaf), Is.False);
    }

    private const string Leaf = "unique-selfharvest";
    private static SelectorUniqueRulePrototype Rule(int a = 17, int b = 29) => new()
    {
        Species = "test-plant", Property = "selfharvest",
        CostCents = new() { ["TestA"] = a, ["TestB"] = b },
    };

    private static GenomeMap Ordinary() => GenomeMapGenerator.Generate("test-round", "test-plant", [],
        Content.Shared.Botany.Selector.Effects.EffectCatalog.GeneratorProperties);

    private static SelectorUniqueRound Round(params SelectorUniqueRulePrototype[] rules) =>
        new(rules, (s, _) => s == "test-plant", id => id is "TestA" or "TestB");

    [Test]
    public void TomatoMeatConsumesOneComputedReserve()
    {
        var quantity = new Content.Shared.Botany.Components.PlantChemQuantity
        {
            Min = FixedPoint2.New(1), Max = FixedPoint2.New(5), PotencyDivisor = 20,
        };
        foreach (var potency in new[] { 10f, 40f, 100f })
        {
            var produced = quantity.GetAmount(potency);
            var reserve = new RareHarvestReserveComponent { Reagent = "DLFangsap", Cents = produced.Value };
            var cut = new Solution();
            var debris = new Solution();
            Assert.That(RareHarvestSystem.TryTransferReserve(reserve, cut), Is.True);
            Assert.That(RareHarvestSystem.TryTransferReserve(reserve, debris), Is.False);
            Assert.That(cut.GetTotalPrototypeQuantity("DLFangsap"), Is.EqualTo(produced));
            Assert.That(debris.Volume.Value, Is.Zero);
        }
    }

    [Test]
    public void EverySpeciesGetsDetachedSelfHarvest()
    {
        foreach (var seed in new[] { "alpha", "beta", "gamma", "delta" })
        {
            var rule = Rule();
            rule.Species = "*";
            rule.CostCents = new() { ["DLAurelin"] = 3000, ["DLFangsap"] = 3000 };
            var round = new SelectorUniqueRound([rule], (_, _) => true, _ => true);
            foreach (var species in new[] { "AmbrosiaDeusPlants", "KillerTomatoPlants", "DLBumanPlants", "AloePlants" })
            {
                var ordinary = GenomeMapGenerator.Generate(seed, species, [],
                    Content.Shared.Botany.Selector.Effects.EffectCatalog.GeneratorProperties);
                var map = round.Map(ordinary);
                var leaf = map.Nodes.Single(n => n.Kind == NodeKind.Unique);
                Assert.That(map.Edges, Is.EqualTo(ordinary.Edges));
                var owned = new HashSet<string> { "root" };
                var view = GenomePurchaseGate.TryCreateView(map, 4, 4, seed, species, owned)!;
                var quote = round.Quote(view, new(view.Identity, [leaf.Id], null))!;
                Assert.That(quote.CostCents.Values, Is.EqualTo(new[] { 3000, 3000 }));
            }
        }
    }

    [Test]
    public void SleepTransitionsAndResourceGate()
    {
        foreach (var (water, food, heat, pressure) in new[] {
            (10f, 8f, false, false), (20f, 5f, false, false),
            (20f, 8f, true, false), (20f, 8f, false, true) })
            Assert.That(Content.Shared.Botany.Components.PlantDormancyComponent.NeedsSleep(water, food, heat, pressure), Is.True);
        Assert.That(Content.Shared.Botany.Components.PlantDormancyComponent.NeedsSleep(11, 6, false, false), Is.False);
        var clock = new Content.Shared.Botany.Components.PlantDormancyComponent();
        Assert.That(clock.Transition(true, 37), Is.True);
        Assert.That(clock.Transition(true, 37), Is.False);
        Assert.That(clock.Transition(false, 37), Is.True);
        Assert.That(clock.GrowthAge(37), Is.Zero);
        Assert.That(clock.Transition(false, 40), Is.False);
        Assert.That(clock.GrowthAge(40), Is.EqualTo(3));

        var sleep = Rule();
        sleep.Species = "*";
        sleep.Property = "sleep";
        sleep.CostCents = new() { ["DLFangsap"] = 3000, ["DLBumanin"] = 3000 };
        var harvest = Rule();
        harvest.Species = "*";
        foreach (var seed in new[] { "one", "two", "three" })
        {
            var round = new SelectorUniqueRound([sleep, harvest], (_, _) => true, _ => true);
            foreach (var species in new[] { "KillerTomatoPlants", "DLBumanPlants", "AloePlants" })
            {
                var ordinary = GenomeMapGenerator.Generate(seed, species, [],
                    Content.Shared.Botany.Selector.Effects.EffectCatalog.GeneratorProperties);
                var map = round.Map(ordinary);
                Assert.That(map.Nodes.Where(n => n.Kind == NodeKind.Unique).Select(n => n.PropertyId),
                    Is.EquivalentTo(new[] { "sleep", "selfharvest" }));
                const string leaf = "unique-sleep";
                Assert.That(map.Edges, Is.EqualTo(ordinary.Edges));
                var view = GenomePurchaseGate.TryCreateView(map, 4, 4, seed, species,
                    new HashSet<string> { "root" })!;
                var request = new SelectorPurchaseRequest(view.Identity, [leaf], null);
                var quote = round.Quote(view, request)!;
                var ctx = new SelectorPaymentContext(new(1), new(2), new(3), new(4), new(3));
                var source = new SolutionComponent();
                source.Solution.MaxVolume = FixedPoint2.New(100);
                source.Solution.AddReagent("DLFangsap", FixedPoint2.New(30));
                Assert.That(SelectorUniqueTicket.Issue(ctx, quote, source, () => true), Is.Null);
                Assert.That(source.Solution.Volume, Is.EqualTo(FixedPoint2.New(30)));
                source.Solution.AddReagent("DLBumanin", FixedPoint2.New(30));
                var ticket = SelectorUniqueTicket.Issue(ctx, quote, source, () => true)!;
                SelectorAtomicStatus Run() => ticket.Execute(() => true, () => round.Quote(view, request),
                    () => new Stage(true), () => SelectorUniqueDebit.Prepare(source, quote, () => true));
                Assert.That(Run(), Is.EqualTo(SelectorAtomicStatus.Committed));
                Assert.That(Run(), Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
                Assert.That(source.Solution.Volume.Value, Is.Zero);
                var state = new Content.Shared.Botany.Components.PlantSelectorStateComponent
                {
                    SpeciesId = species, RoundSeed = seed, OwnedNodes = new(view.Owned) { leaf },
                };
                var native = new Content.Shared.Botany.Selector.Effects.GameGenomeBaseline(species, null,
                    new(3, 10, 10, 3, 25, 100, 1, 1, 1, Content.Shared.Botany.Components.HarvestType.Repeat, false), null);
                Assert.That(PlantSelectorEffectiveStatsSystem.Resolve(native, state, map).SleepWithoutWater, Is.True);
                state.SpeciesId = "other-species";
                Assert.That(PlantSelectorEffectiveStatsSystem.Resolve(native, state, map).SleepWithoutWater, Is.False);
                var reset = GenomePurchaseGate.TryCreateView(map, 4, 4, seed, "other-species", new HashSet<string> { "root", leaf });
                Assert.That(reset!.Owned, Is.EquivalentTo(new[] { "root" }));
            }
        }
    }

    [Test]
    public void InvalidRulesOmitLeaf()
    {
        var noCost = Rule();
        noCost.CostCents.Clear();
        var single = Rule();
        single.CostCents.Remove("TestA");
        var unknown = Rule();
        unknown.CostCents.Remove("TestA");
        unknown.CostCents["Missing"] = 3;
        var mutagen = Rule();
        mutagen.CostCents.Remove("TestA");
        mutagen.CostCents["UnstableMutagen"] = 3;
        var ordinary = Ordinary();
        foreach (var round in new[] { Round(), Round(noCost), Round(single), Round(unknown), Round(mutagen),
                     Round(Rule(0)), Round(Rule(-1)), Round(Rule(int.MaxValue)), Round(Rule(), Rule()),
                     new SelectorUniqueRound([Rule()], (_, _) => false, _ => true) })
            Assert.That(round.Map(ordinary), Is.SameAs(ordinary));
    }

    [TestCase("success")]
    [TestCase("short-A")]
    [TestCase("short-B")]
    [TestCase("stale")]
    [TestCase("session")]
    [TestCase("source-moved")]
    [TestCase("apply-failed")]
    public void AuthoritativePurchase(string scenario)
    {
        var rule = Rule();
        var round = Round(rule);
        var ordinary = Ordinary();
        var map = round.Map(ordinary);
        rule.CostCents.Clear();
        Assert.That(round.Map(ordinary), Is.SameAs(map));
        SelectorPurchaseView View(params string[] ids) => GenomePurchaseGate.TryCreateView(map, 4, 4,
            map.RoundSeed, map.SpeciesId, new HashSet<string>(ids))!;
        Assert.That(map.Edges, Is.EqualTo(ordinary.Edges));
        var owned = new[] { "root" };
        var view = View(owned);
        var request = new SelectorPurchaseRequest(view.Identity, [Leaf], null);
        var quote = round.Quote(view, request)!;
        Assert.That(quote.CostCents.Values, Is.EqualTo(new[] { 17, 29 }));
        Assert.That(round.Quote(View("root"), request with { Expected = View("root").Identity }), Is.Not.Null);
        Assert.That(GenomePurchase.QuotePlan(map, new HashSet<string> { "root", Leaf }, [], 0).Error, Is.EqualTo(PurchaseError.Empty));
        var ordinaryNeighbor = ordinary.Edges.First(e => e.From == "root" || e.To == "root");
        var normalId = ordinaryNeighbor.From == "root" ? ordinaryNeighbor.To : ordinaryNeighbor.From;
        var ordinaryQuote = GenomePurchase.QuotePlanRequirements(map, new HashSet<string> { "root" }, [normalId]);
        var uniqueOwnedQuote = GenomePurchase.QuotePlanRequirements(map, new HashSet<string> { "root", Leaf }, [normalId]);
        Assert.That(ordinaryQuote.Accepted, Is.True);
        Assert.That(uniqueOwnedQuote.Cost, Is.EqualTo(ordinaryQuote.Cost));
        Assert.That(round.Quote(View(owned.Append(Leaf).ToArray()), request), Is.Null);
        Assert.That(Round(Rule()).Quote(view, request), Is.Null);
        Assert.That(GenomePurchaseGate.Prepare(view, request, 999999).Ready, Is.False);

        var context = new SelectorPaymentContext(new(1), new(2), new(3), new(4), new(3));
        var source = new SolutionComponent();
        source.Solution.MaxVolume = FixedPoint2.New(2);
        source.Solution.AddReagent("TestA", FixedPoint2.FromCents(23));
        source.Solution.AddReagent("TestB", FixedPoint2.FromCents(33));
        var ticket = SelectorUniqueTicket.Issue(context, quote, source, () => true)!;
        Assert.That(SelectorUniqueTicket.Issue(context with { Source = new(5) }, quote, source, () => true), Is.Null);
        if (scenario == "short-A" || scenario == "short-B")
        {
            source.Solution.RemoveReagent(scenario == "short-A" ? "TestA" : "TestB", FixedPoint2.FromCents(10));
            Assert.That(SelectorUniqueTicket.Issue(context, quote, source, () => true), Is.Null);
        }
        var original = source.Solution;
        var before = original.Contents.Select(r => (r.Reagent.Prototype.Id, r.Quantity.Value)).ToArray();
        var mutation = new Stage(scenario != "apply-failed");
        bool reserved = false;
        SelectorAtomicStatus Run() => ticket.Execute(
            () => !reserved || scenario != "session",
            () => reserved && scenario == "stale" ? null : round.Quote(view, request),
            () => mutation,
            () => { reserved = true; return SelectorUniqueDebit.Prepare(source, quote, () => scenario != "source-moved"); });
        var status = Run();
        var expected = scenario switch
        {
            "success" => SelectorAtomicStatus.Committed,
            "short-A" or "short-B" => SelectorAtomicStatus.PaymentUnavailable,
            "stale" or "session" => SelectorAtomicStatus.StageChanged,
            "source-moved" => SelectorAtomicStatus.DebitSealFailed,
            _ => SelectorAtomicStatus.ApplyFailed
        };
        Assert.That(status, Is.EqualTo(expected));
        Assert.That(Run(), Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
        Assert.That(mutation.Learned, Is.EqualTo(scenario == "success"));
        if (scenario == "success")
        {
            Assert.That(source.Solution.GetTotalPrototypeQuantity("TestA").Value, Is.EqualTo(6));
            Assert.That(source.Solution.GetTotalPrototypeQuantity("TestB").Value, Is.EqualTo(4));
        }
        else
        {
            Assert.That(source.Solution, Is.SameAs(original));
            Assert.That(original.Contents.Select(r => (r.Reagent.Prototype.Id, r.Quantity.Value)), Is.EqualTo(before));
        }
    }

    private sealed class Stage(bool canApply) : ISelectorStagedMutation
    {
        internal bool Learned;
        private bool _sealed;
        public bool IsCurrent() => !Learned;
        public bool TryApply() => Learned = canApply;
        public void Seal() => _sealed = true;
        public void Dispose() { if (!_sealed) Learned = false; }
    }
}
