#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Systems;
using Content.Shared.Containers.ItemSlots;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

/// <summary>Mixed physical/network action sequences, using the live analyzer and mounted selector.
/// The test controls initial plants and the round map seed only; it never edits their genomes or
/// reagent balances during the sequence. Each step is checked against an independent ledger.</summary>
[TestFixture]
public sealed class BotanySeededInteractionChaosTests : InteractionTest
{
    private static readonly PlantGene[] Genes = [PlantGene.Endurance, PlantGene.Yield, PlantGene.Lifespan,
        PlantGene.Maturation, PlantGene.Production, PlantGene.Potency, PlantGene.WaterConsumption, (PlantGene)255];
    private readonly Dictionary<(PlantGene Gene, float Value), int> _bank = new();
    private readonly List<Specimen> _specimens = new();
    private readonly Dictionary<EntProtoId, (Dictionary<PlantGene, float> Genes, string Chemistry)> _templates = new();
    private NetEntity _device;
    private EntityUid _module;
    private BigInteger _mutagen = 12000;
    private long _requestId;
    private int _acceptedCaptures, _paidApplications, _purchases, _plantings;

    private sealed class Specimen(NetEntity click, NetEntity target, EntityUid uid, EntProtoId species, bool packet,
        Dictionary<PlantGene,float> genes, string chemistry)
    {
        public readonly NetEntity Click = click, Target = target;
        public readonly EntityUid Uid = uid;
        public readonly EntProtoId Species = species;
        public readonly bool Packet = packet;
        public readonly Dictionary<PlantGene,float> Genes = genes;
        public readonly string Chemistry = chemistry;
        public readonly HashSet<PlantGene> Extracted = [];
        public readonly HashSet<string> Owned = new(StringComparer.Ordinal) { "root" };
        public bool Alive = true;
    }

    // Fixed independent ordinary-gene rules. Do not call AnalyzerGeneSample.TryCapture/CanApply
    // to decide whether the action under test should succeed.
    private static bool Ordinary(PlantGene gene, float value) => float.IsFinite(value) && gene switch
    {
        PlantGene.Endurance => value > 0, PlantGene.Lifespan => value >= 0,
        PlantGene.Maturation => value >= 1, PlantGene.Production => value >= 3,
        PlantGene.Potency => value >= 0 && value <= 50,
        PlantGene.Yield => value >= 0 && value <= 6 && value == MathF.Truncate(value),
        _ => false,
    };

    private Dictionary<PlantGene,float> RawGenes(EntityUid? uid, EntProtoId species)
    {
        Assert.That(SEntMan.System<BotanySystem>().TryGetPlantComponent<PlantComponent>(uid, species, out var p), Is.True);
        return new() { [PlantGene.Endurance] = p!.Endurance, [PlantGene.Yield] = p.Yield,
            [PlantGene.Lifespan] = p.Lifespan, [PlantGene.Maturation] = p.Maturation,
            [PlantGene.Production] = p.Production, [PlantGene.Potency] = p.Potency };
    }

    private string Chemistry(EntityUid? uid, EntProtoId species)
    {
        Assert.That(SEntMan.System<BotanySystem>().TryGetPlantComponent<PlantChemicalsComponent>(uid,species,out var p), Is.True);
        return string.Join("|", p!.Chemicals.OrderBy(kv => kv.Key.Id, StringComparer.Ordinal).Select(kv =>
            FormattableString.Invariant($"{kv.Key.Id}:{kv.Value.Min.Value}:{kv.Value.Max.Value}:{kv.Value.PotencyDivisor:R}:{kv.Value.Inherent}:{kv.Value.SpeciesOnly}")))
            + $"/{p.SpeciesVariant}/{p.SynthesisLocked}";
    }

    private Specimen Remember(NetEntity click, EntityUid uid, EntProtoId species, bool packet)
    {
        var snapshot = packet ? SEntMan.GetComponent<SeedComponent>(uid).PlantData : uid;
        var item = new Specimen(click, SEntMan.GetNetEntity(uid), uid, species, packet,
            RawGenes(snapshot, species), Chemistry(snapshot, species));
        _specimens.Add(item);
        _templates.TryAdd(species, (RawGenes(null, species), Chemistry(null, species)));
        return item;
    }

    private async Task<Specimen> Planted(string species)
    {
        var tray = await SpawnTarget("hydroponicsTray");
        Specimen specimen = default!;
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAtPosition(species, SEntMan.GetCoordinates(TargetCoords));
            SEntMan.System<PlantTraySystem>().PlantingPlantInTray(ToServer(tray), uid);
            // Fixed healthy specimens isolate protocol chaos from non-seeded world RNG.
            SEntMan.GetComponent<PlantHolderComponent>(uid).NextUpdate = TimeSpan.MaxValue;
            specimen = Remember(tray, uid, new EntProtoId(species), false);
        });
        await RunTicks(5);
        return specimen;
    }

    private async Task<Specimen> Packet(string prototype)
    {
        var target = await SpawnTarget(prototype);
        Specimen specimen = default!;
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(target);
            specimen = Remember(target, uid, SEntMan.GetComponent<SeedComponent>(uid).PlantProtoId, true);
        });
        return specimen;
    }

    [TestCase(17)]
    [TestCase(881)]
    [TestCase(20261230)]
    public async Task SeededMixedPlayerActionsPreserveSamplesStockAndUnrelatedGenomes(int chaosSeed)
    {
        var rng = new Random(chaosSeed);
        // Stable round map and iteration order make the generated operation schedule reproducible.
        await Server.WaitAssertion(() =>
        {
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            var map = SEntMan.System<PlantSelectorMapSystem>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(PlantSelectorMapSystem).GetField("_roundSeed", flags)!.SetValue(map, "chaos-" + chaosSeed);
            typeof(PlantSelectorMapSystem).GetField("_round", flags)!.SetValue(map, null);
            typeof(PlantSelectorMapSystem).GetField("_unique", flags)!.SetValue(map, null);
        });
        var tomato = await Planted("TomatoPlants");
        var aloe = await Planted("AloePlants");
        await Planted("DeepLagoonCoffeePlant");
        var packet = await Packet("AloeSeeds");
        await Packet("TomatoSeeds");
        var toPlant = await Packet("WheatSeeds");
        _device = await SpawnTarget("PlantAnalyzer");
        await Server.WaitAssertion(() =>
        {
            _module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(TargetCoords));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(_device), PlantSelectorModuleComponent.SlotId, _module, null), Is.True);
        });
        // Real sealed starting bottles; no direct payment-system credit or stock injection.
        for (var i = 0; i < 4; i++)
        {
            await PlaceInHands("UnstableMutagenChemistryBottle", enableToggleable: false);
            await ClientUse(_device);
            await Drop();
        }
        await ClientUse(_device);
        await AssertHeld();
        await Verify("initial stock");

        // Guarantee that the seeded tail cannot degenerate into exclusively rejected requests.
        await Gene(tomato, PlantGene.Yield, PlantGeneAction.Capture, 0, 2);
        await Gene(aloe, PlantGene.Yield, PlantGeneAction.Apply, tomato.Genes[PlantGene.Yield], 2);
        await Gene(packet, PlantGene.Potency, PlantGeneAction.Capture, 0, 2);
        Assert.That(packet.Alive, Is.False);
        await Selector(tomato, 0, rng);
        // A genuine ordinary gene purchase may replace the seed snapshot while a mounted
        // selector quote is pending. The old quote must not spend or resurrect that snapshot.
        await Selector(toPlant, 5, rng);
        await Verify("prefix changed genome invalidates outstanding selector quote");
        await Selector(toPlant, 0, rng);
        await Plant(toPlant);
        await Verify("prefix valid capture/apply/seed payment/selector payment/planting");

        for (var step = 0; step < 36; step++)
        {
            var candidates = _specimens.Where(s => s.Alive).ToArray();
            var s = candidates[rng.Next(candidates.Length)];
            var action = step < 11 ? step : rng.Next(11);
            var label = $"seed={chaosSeed} step={step} op={action} target={s.Species.Id}/{s.Target} packet={s.Packet}";
            TestContext.Progress.WriteLine(label);
            switch (action)
            {
                case 0: case 3:
                    await Gene(s, Genes[rng.Next(Genes.Length)], PlantGeneAction.Capture, 0, action == 3 ? 2 : 1);
                    break;
                case 1: case 2:
                    var keys = _bank.Keys.OrderBy(k => k.Gene).ThenBy(k => k.Value).ToArray();
                    var key = keys.Length > 0 && rng.Next(4) != 0 ? keys[rng.Next(keys.Length)] : (Genes[rng.Next(Genes.Length)], -1f);
                    await Gene(s, key.Item1, action == 1 ? PlantGeneAction.Apply : PlantGeneAction.Clear, key.Item2, 2);
                    break;
                case 4:
                    var stale = await Scan(s);
                    var next = candidates.First(x => x != s);
                    await Scan(next);
                    await SendGene(stale, PlantGene.Yield, PlantGeneAction.Capture, 0, 2);
                    break;
                case 5: await Selector(s, 1, rng); break; // immediate exact purchase + replay
                case 6: await Selector(s, 2, rng); break; // quote, change specimen, stale confirmation
                case 7: await Selector(s, 3, rng); break; // quote, close, reopen, stale confirmation
                case 8:
                    var beforeDrop = await Scan(s);
                    await Drop();
                    await RunTicks(36);
                    await ClientUse(_device);
                    await AssertHeld();
                    await Scan(candidates.First(x => x != s));
                    await SendGene(beforeDrop, PlantGene.Yield, PlantGeneAction.Capture, 0, 2);
                    break;
                case 9:
                    var available = candidates.Where(x => x.Packet).ToArray();
                    if (available.Length > 0)
                        await Plant(available[rng.Next(available.Length)]);
                    else
                        await Selector(s, 4, rng);
                    break;
                case 10: await Selector(s, 4, rng); break; // deliberately incorrect displayed price
            }
            await Verify(label);
        }
        Assert.That(_acceptedCaptures, Is.GreaterThanOrEqualTo(2));
        Assert.That(_paidApplications, Is.GreaterThanOrEqualTo(1));
        Assert.That(_purchases, Is.GreaterThanOrEqualTo(1));
        Assert.That(_plantings, Is.GreaterThanOrEqualTo(1));
        TestContext.Progress.WriteLine($"seed={chaosSeed} captures={_acceptedCaptures} applications={_paidApplications} purchases={_purchases} planted={_plantings} remaining={_mutagen} cents");
    }

    private async Task ClientUse(NetEntity target)
    {
        NetCoordinates coords = default;
        await Server.WaitAssertion(() => coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(ToServer(target)).Coordinates));
        Target = target;
        await PressKey(EngineKeyFunctions.Use, coordinates: coords, cursorEntity: target);
        await RunTicks(5);
    }

    private Task AssertHeld() => Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.EqualTo(ToServer(_device))));

    private async Task<BotanyAnalyzerState> Scan(Specimen s)
    {
        await ClientUse(s.Click);
        await RunTicks(36);
        BotanyAnalyzerState result = default!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(_device), PlantAnalyzerUiKey.Key, out var state), Is.True);
            result = state!;
            Assert.That(result.Target, Is.EqualTo(s.Target));
            Assert.That(result.CanEdit, Is.True);
            Assert.That(result.Genes, Is.EquivalentTo(s.Genes));
        });
        return result;
    }

    private async Task SendGene(BotanyAnalyzerState state, PlantGene gene, PlantGeneAction action, float value, int repeats)
    {
        await Client.WaitAssertion(() =>
        {
            for (var i = 0; i < repeats; i++)
                CUiSys.ClientSendUiMessage(ToClient(_device), PlantAnalyzerUiKey.Key,
                    new PlantGeneMessage(state.Target, state.GeneRevision, gene, action, value));
        });
        await RunTicks(12);
    }

    private async Task Gene(Specimen s, PlantGene gene, PlantGeneAction action, float value, int repeats, BotanyAnalyzerState? existing = null)
    {
        var state = existing ?? await Scan(s);
        await SendGene(state, gene, action, value, repeats);
        // All repeated messages use one exact revision: at most one action can commit.
        if (action == PlantGeneAction.Capture && s.Genes.TryGetValue(gene, out var current) && Ordinary(gene,current) &&
            (s.Packet || s.Extracted.Add(gene)))
        {
            _bank[(gene,current)] = _bank.GetValueOrDefault((gene,current)) + 1;
            _acceptedCaptures++;
            if (s.Packet) s.Alive = false;
        }
        else if (_bank.TryGetValue((gene,value), out var count) && (action == PlantGeneAction.Clear ||
            action == PlantGeneAction.Apply && s.Genes.TryGetValue(gene,out current) && current != value))
        {
            if (count == 1) _bank.Remove((gene,value)); else _bank[(gene,value)] = count - 1;
            if (action == PlantGeneAction.Apply) { s.Genes[gene] = value; _paidApplications++; }
        }
    }

    private async Task<BotanySelectorState> OpenSelector(Specimen s)
    {
        var scan = await Scan(s);
        await Client.WaitAssertion(() => CUiSys.ClientSendUiMessage(ToClient(_device), PlantAnalyzerUiKey.Key,
            new SelectorOpenMessage(scan.Target, scan.GeneRevision)));
        await RunTicks(12);
        BotanySelectorState state = default!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(_device), PlantSelectorUiKey.Key, out var actual), Is.True);
            state = actual!;
            Assert.That(state.Target, Is.EqualTo(s.Target));
            Assert.That(state.Owned, Is.EquivalentTo(s.Owned));
            Assert.That(state.StoredMutagenCents, Is.EqualTo(_mutagen.ToString(CultureInfo.InvariantCulture)));
        });
        return state;
    }

    private async Task SendPlan(SelectorPlanMessage message, int repeats = 1)
    {
        await Client.WaitAssertion(() =>
        {
            for (var i = 0; i < repeats; i++)
                CUiSys.ClientSendUiMessage(ToClient(_device), PlantSelectorUiKey.Key, message);
        });
        await RunTicks(12);
    }

    private async Task Selector(Specimen s, int mode, Random rng)
    {
        var state = await OpenSelector(s);
        var map = state.ToMap();
        var possible = map.Nodes.Where(n => (n.Kind is NodeKind.Minor or NodeKind.Major or NodeKind.Keystone) && !s.Owned.Contains(n.Id))
            .Select(n => (n.Id, Quote: GenomePurchase.QuotePlanRequirements(map, s.Owned, [n.Id])))
            .Where(n => n.Quote.Accepted).OrderBy(n => n.Id, StringComparer.Ordinal).ToArray();
        Assert.That(possible, Is.Not.Empty);
        var choice = possible[rng.Next(possible.Length)];
        var price = choice.Quote.Cost;
        var id = ++_requestId;
        var plan = new[] { choice.Id };
        SelectorPlanMessage Message(bool confirm, bool immediately, BigInteger cost) => new(id, state.SessionId,
            state.Target, state.RoundSeed, state.SpeciesId, state.Revision, plan, null, plan,
            cost.ToString(CultureInfo.InvariantCulture), confirm, state.StateVersion, immediately);
        if (mode == 0)
        {
            await SendPlan(Message(false,false,price));
            await SendPlan(Message(true,false,price),2);
        }
        else if (mode == 1)
            await SendPlan(Message(false,true,price),2);
        else if (mode == 4)
            await SendPlan(Message(false,true,price + 1),2);
        else
        {
            await SendPlan(Message(false,false,price));
            if (mode == 2)
                await OpenSelector(_specimens.First(x => x.Alive && x != s));
            else if (mode == 3)
            {
                Target = _device;
                await CloseBui(PlantSelectorUiKey.Key);
                await OpenSelector(s);
            }
            else
            {
                BotanyAnalyzerState scan = default!;
                await Client.WaitAssertion(() =>
                {
                    Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(_device), PlantAnalyzerUiKey.Key, out var actual), Is.True);
                    scan = actual!;
                });
                var sample = _bank.Keys.First(k => s.Genes.TryGetValue(k.Gene,out var current) && current != k.Value);
                await Gene(s,sample.Gene,PlantGeneAction.Apply,sample.Value,1,scan);
            }
            await SendPlan(Message(true,false,price),2);
        }
        if ((mode == 0 || mode == 1) && _mutagen >= price * 100)
        {
            _mutagen -= price * 100;
            s.Owned.Add(choice.Id);
            _purchases++;
        }
    }

    private async Task Plant(Specimen old)
    {
        var tray = await SpawnTarget("hydroponicsTray");
        await Drop();
        await ClientUse(old.Click);
        await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.EqualTo(old.Uid)));
        await ClientUse(tray);
        Specimen child = default!;
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.GetComponent<PlantTrayComponent>(ToServer(tray)).PlantEntity!.Value;
            SEntMan.GetComponent<PlantHolderComponent>(uid).NextUpdate = TimeSpan.MaxValue;
            child = Remember(tray, uid, old.Species, false);
            Assert.That(child.Genes, Is.EquivalentTo(old.Genes));
            Assert.That(child.Chemistry, Is.EqualTo(old.Chemistry));
            child.Owned.UnionWith(old.Owned);
            old.Alive = false;
        });
        await ClientUse(_device);
        await AssertHeld();
        _plantings++;
    }

    private Task Verify(string label) => Server.WaitAssertion(() =>
    {
        var bank = SEntMan.GetComponent<PlantAnalyzerComponent>(ToServer(_device)).Bank;
        Assert.That(bank, Is.EquivalentTo(_bank.Select(kv => new AnalyzerGeneSample(kv.Key.Gene, kv.Key.Value, kv.Value))), label);
        Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(_module,out var stock), Is.True, label);
        Assert.That(stock, Is.EqualTo(_mutagen), label);
        var snapshots = new HashSet<EntityUid>();
        foreach (var s in _specimens)
        {
            var live = SEntMan.EntityExists(s.Uid) && !SEntMan.IsQueuedForDeletion(s.Uid);
            Assert.That(live, Is.EqualTo(s.Alive), $"{label}: {s.Species.Id}/{s.Target} physical existence");
            if (!live) continue;
            EntityUid? genetics = s.Uid;
            if (s.Packet)
            {
                var packet = SEntMan.GetComponent<SeedComponent>(s.Uid);
                Assert.That(packet.PlantProtoId, Is.EqualTo(s.Species), label);
                genetics = packet.PlantData;
                if (genetics is { } snapshot)
                {
                    Assert.That(snapshots.Add(snapshot), Is.True, label + ": alias between packets");
                    Assert.That(SEntMan.GetComponent<TransformComponent>(snapshot).ParentUid, Is.EqualTo(s.Uid), label);
                }
            }
            else
            {
                Assert.That(SEntMan.GetComponent<PlantTrayComponent>(ToServer(s.Click)).PlantEntity, Is.EqualTo(s.Uid), label);
                Assert.That(SEntMan.GetComponent<PlantHolderComponent>(s.Uid).ExtractedGenes, Is.EquivalentTo(s.Extracted), label);
            }
            Assert.That(RawGenes(genetics,s.Species), Is.EquivalentTo(s.Genes), $"{label}: {s.Species.Id}/{s.Target} raw genes");
            Assert.That(Chemistry(genetics,s.Species), Is.EqualTo(s.Chemistry), $"{label}: {s.Species.Id}/{s.Target} species chemistry");
            var actual = genetics is { } g && SEntMan.TryGetComponent<PlantSelectorStateComponent>(g,out var progress)
                ? progress.OwnedNodes : new HashSet<string>(StringComparer.Ordinal) { "root" };
            Assert.That(actual, Is.EquivalentTo(s.Owned), $"{label}: {s.Species.Id}/{s.Target} purchased nodes");
        }
        foreach (var (species, expected) in _templates)
        {
            Assert.That(RawGenes(null,species), Is.EquivalentTo(expected.Genes), label + ": global template changed");
            Assert.That(Chemistry(null,species), Is.EqualTo(expected.Chemistry), label + ": template chemistry changed");
        }
    });
}
