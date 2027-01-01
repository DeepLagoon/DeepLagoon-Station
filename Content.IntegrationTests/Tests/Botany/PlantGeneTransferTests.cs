#nullable enable
using System.Linq;
using Content.Shared.Botany.Items.Components;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantGeneTransferTests : InteractionTest
{
    private NetEntity _device;
    private NetEntity _coffeeTray;
    private NetEntity _aloeTray;
    private EntityUid _coffee;
    private EntityUid _aloe;

    private async Task Prepare()
    {
        _device = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        _coffeeTray = await SpawnTarget("hydroponicsTray");
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(TargetCoords);
            _aloeTray = SEntMan.GetNetEntity(SEntMan.SpawnAtPosition("hydroponicsTray", coords));
            _coffee = Plant(_coffeeTray, "DeepLagoonCoffeePlant");
            _aloe = Plant(_aloeTray, "AloePlants");

            EntityUid Plant(NetEntity tray, string id)
            {
                var plant = SEntMan.SpawnAtPosition(id, coords);
                SEntMan.System<PlantTraySystem>().PlantingPlantInTray(ToServer(tray), plant);
                SEntMan.GetComponent<PlantHolderComponent>(plant).NextUpdate = TimeSpan.MaxValue;
                return plant;
            }
        });
    }

    private async Task Scan(NetEntity tray)
    {
        await Server.WaitAssertion(() =>
        {
            var device = ToServer(_device);
            var ev = new AfterInteractEvent(SPlayer, device, ToServer(tray), SEntMan.GetCoordinates(TargetCoords), true);
            SEntMan.EventBus.RaiseLocalEvent(device, ev);
            Assert.That(ev.Handled, Is.True);
        });
        await RunTicks(36);
    }

    private BotanyAnalyzerState Read()
    {
        Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(_device), PlantAnalyzerUiKey.Key,
            out var state), Is.True);
        return state!;
    }

    private async Task Send(PlantGene gene, PlantGeneAction action, BotanyAnalyzerState? stale = null)
    {
        await Client.WaitAssertion(() =>
        {
            var state = stale ?? Read();
            CUiSys.ClientSendUiMessage(ToClient(_device), PlantAnalyzerUiKey.Key,
                new PlantGeneMessage(state.Target, state.GeneRevision, gene, action,
                    state.Bank.FirstOrDefault(entry => entry.Gene == gene).Value));
        });
        await RunTicks(10);
    }

    [Test]
    public async Task TransferOnlySelectedGeneFromAdvancedDonor()
    {
        await Prepare();
        await Server.WaitPost(() =>
        {
            var plants = SEntMan.System<PlantSystem>();
            plants.AdjustLifespan(_coffee, 17);
            plants.AdjustPotency(_coffee, 46);
            plants.AdjustYield(_coffee, 8);
        });

        await Scan(_coffeeTray);
        await Client.WaitAssertion(() =>
        {
            Assert.That(Read().Genes.Count, Is.EqualTo(6));
            Assert.That(Read().Genes[PlantGene.Production], Is.EqualTo(1));
        });
        foreach (var gene in new[] { PlantGene.Production, PlantGene.Yield, PlantGene.Potency, (PlantGene) 255 })
        {
            await Send(gene, PlantGeneAction.Capture);
            await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        }

        await Send(PlantGene.Lifespan, PlantGeneAction.Capture);
        await Client.WaitAssertion(() =>
        {
            Assert.That(Read().Bank.Single().Value, Is.EqualTo(42));
        });

        await Scan(_aloeTray);
        BotanyAnalyzerState before = default!;
        await Client.WaitAssertion(() =>
        {
            before = Read();
            Assert.That(before.Genes[PlantGene.Lifespan], Is.EqualTo(25));
        });

        await Send(PlantGene.Yield, PlantGeneAction.Apply);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Not.Empty));
        await Send(PlantGene.Lifespan, PlantGeneAction.Apply);
        await Client.WaitAssertion(() =>
        {
            var after = Read();
            Assert.That(after.Bank, Is.Empty);
            Assert.That(after.Chemicals, Is.EquivalentTo(before.Chemicals));
            Assert.That(after.Growth, Is.EqualTo(before.Growth));
            foreach (var (gene, value) in before.Genes)
                Assert.That(after.Genes[gene], Is.EqualTo(gene == PlantGene.Lifespan ? 42 : value), gene.ToString());
        });
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<PlantComponent>(_aloe).Lifespan, Is.EqualTo(42));
            var donor = SEntMan.GetComponent<PlantComponent>(_coffee);
            Assert.That(donor.Lifespan, Is.EqualTo(42));
            Assert.That(donor.Production, Is.EqualTo(1));
            Assert.That(donor.Yield, Is.EqualTo(10));
            Assert.That(donor.Potency, Is.EqualTo(51));
        });

    }

    [Test]
    public async Task InclusiveLimitsAndStaleSelection()
    {
        await Prepare();
        await Server.WaitPost(() =>
        {
            var plants = SEntMan.System<PlantSystem>();
            plants.AdjustPotency(_coffee, 45);
            plants.AdjustYield(_coffee, 4);
            plants.AdjustProduction(_coffee, 2);
        });
        await Scan(_coffeeTray);
        BotanyAnalyzerState first = default!;
        await Client.WaitAssertion(() => first = Read());
        foreach (var (gene, value) in new[] { (PlantGene.Potency, 50), (PlantGene.Yield, 6), (PlantGene.Production, 3) })
        {
            await Send(gene, PlantGeneAction.Capture);
            await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Value, Is.EqualTo(value)));
            await Send(gene, PlantGeneAction.Clear);
            await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        }

        await Send(PlantGene.Potency, PlantGeneAction.Capture, first);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        await Send(PlantGene.Potency, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        await Send(PlantGene.Endurance, PlantGeneAction.Capture);
        await Drop();
        await RunTicks(20);
        await Client.WaitAssertion(() => Assert.That(Read().CanEdit, Is.False));
        await Send(PlantGene.Endurance, PlantGeneAction.Clear);
        await Server.WaitAssertion(() => Assert.That(
            SEntMan.GetComponent<PlantAnalyzerComponent>(ToServer(_device)).Bank, Has.Count.EqualTo(1)));
    }

    [Test]
    public async Task ChangedRecipientRequiresNewPreview()
    {
        await Prepare();
        await Scan(_coffeeTray);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Scan(_aloeTray);
        BotanyAnalyzerState before = default!;
        await Client.WaitAssertion(() =>
        {
            before = Read();
            Assert.That(before.Bank.Single().Value, Is.EqualTo(2));
        });
        await Server.WaitPost(() => SEntMan.System<PlantSystem>().AdjustYield(_aloe, 1));
        await RunTicks(8);
        await Send(PlantGene.Yield, PlantGeneAction.Apply, before);
        await Client.WaitAssertion(() =>
        {
            Assert.That(Read().Genes[PlantGene.Yield], Is.EqualTo(4));
            Assert.That(Read().Bank.Single().Value, Is.EqualTo(2));
        });
        await Send(PlantGene.Yield, PlantGeneAction.Apply);
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<PlantComponent>(_aloe).Yield, Is.EqualTo(2)));
    }

    [Test]
    public async Task RepeatedTransfersPreserveEarlierGenesAndClampHealth()
    {
        await Prepare();
        await Server.WaitPost(() => SEntMan.System<PlantSystem>().AdjustEndurance(_coffee, -20));
        foreach (var gene in new[] { PlantGene.Maturation, PlantGene.Potency, PlantGene.Endurance })
        {
            await Scan(_coffeeTray);
            await Send(gene, PlantGeneAction.Capture);
            await Scan(_aloeTray);
            await Send(gene, PlantGeneAction.Apply);
            await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        }

        await Server.WaitAssertion(() =>
        {
            var plant = SEntMan.GetComponent<PlantComponent>(_aloe);
            var holder = SEntMan.GetComponent<PlantHolderComponent>(_aloe);
            Assert.That(plant.Maturation, Is.EqualTo(9));
            Assert.That(plant.Potency, Is.EqualTo(5));
            Assert.That(plant.Endurance, Is.EqualTo(80));
            Assert.That(holder.Health, Is.EqualTo(80));
            Assert.That(plant.Production, Is.EqualTo(3));
            Assert.That(plant.Yield, Is.EqualTo(3));
        });
    }

    [Test]
    public async Task LivingDonorsEachProvideOneCopyEvenAfterBankDeletion()
    {
        await Prepare();
        await Server.WaitPost(() => SEntMan.System<PlantSystem>().AdjustYield(_coffee, 1));
        await Scan(_coffeeTray);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Count, Is.EqualTo(1)));
        await Scan(_aloeTray);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Count, Is.EqualTo(2)));
        await Send(PlantGene.Yield, PlantGeneAction.Clear);
        await Send(PlantGene.Yield, PlantGeneAction.Clear);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        await Scan(_coffeeTray);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
    }

    [Test]
    public async Task SeedCopiesArePaidAndPlantingUsesOnlyThatPacketsGenome()
    {
        await Prepare();
        await Scan(_aloeTray);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Count, Is.EqualTo(1)));
        var packet = await SpawnTarget("AloeSeeds");
        var packetUid = EntityUid.Invalid;
        await Server.WaitPost(() => packetUid = ToServer(packet));
        await Scan(packet);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Server.WaitAssertion(() => Assert.That(SEntMan.Deleted(packetUid), Is.True));
        await Client.WaitAssertion(() =>
        {
            Assert.That(Read().IsSeed, Is.True);
            Assert.That(Read().CanEdit, Is.False);
            Assert.That(Read().Bank.Single().Count, Is.EqualTo(2));
        });
        await Scan(_coffeeTray);
        await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Count, Is.EqualTo(2)));
        await Send(PlantGene.Yield, PlantGeneAction.Apply);
        await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Count, Is.EqualTo(1)));
        await Send(PlantGene.Yield, PlantGeneAction.Apply); // same value: do not spend
        await Client.WaitAssertion(() => Assert.That(Read().Bank.Single().Count, Is.EqualTo(1)));

        var receiver = await SpawnTarget("AloeSeeds");
        await Scan(_coffeeTray);
        await Send(PlantGene.Potency, PlantGeneAction.Capture);
        await Scan(receiver);
        await Send(PlantGene.Potency, PlantGeneAction.Apply);
        await Server.WaitAssertion(() =>
        {
            var seed = SEntMan.GetComponent<SeedComponent>(ToServer(receiver));
            Assert.That(seed.PlantData, Is.Not.Null);
            var botany = SEntMan.System<BotanySystem>();
            var child = SEntMan.SpawnAtPosition(seed.PlantProtoId, SEntMan.GetCoordinates(TargetCoords));
            botany.ApplyPlantSnapshotData(seed.PlantData, child);
            Assert.That(SEntMan.GetComponent<PlantComponent>(child).Potency, Is.EqualTo(5));
            Assert.That(botany.TryGetPlantComponent<PlantComponent>(null, seed.PlantProtoId, out var template), Is.True);
            Assert.That(template!.Potency, Is.Not.EqualTo(5));
        });
    }

    [Test]
    public async Task EnvironmentalGenesAndDeadRecipientAreNotEditable()
    {
        await Prepare();
        await Scan(_coffeeTray);
        await Send(PlantGene.WaterConsumption, PlantGeneAction.Capture);
        await Client.WaitAssertion(() => Assert.That(Read().Bank, Is.Empty));
        await Scan(_aloeTray);
        await Send(PlantGene.Yield, PlantGeneAction.Capture);
        await Scan(_coffeeTray);
        await Server.WaitPost(() => SEntMan.System<PlantHolderSystem>().AdjustsHealth(_coffee, -1000));
        await RunTicks(6);
        await Client.WaitAssertion(() => Assert.That(Read().Genes, Is.Empty));
        await Send(PlantGene.Yield, PlantGeneAction.Apply);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<PlantComponent>(_coffee).Yield, Is.EqualTo(2)));
    }
}
