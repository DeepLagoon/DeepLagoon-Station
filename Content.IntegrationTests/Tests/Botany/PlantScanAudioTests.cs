using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Interaction;
using Robust.Shared.Audio.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantScanAudioTests : InteractionTest
{
    private const string ScanSound = "/Audio/Items/Medical/healthscanner.ogg";

    private async Task Scan(NetEntity device, NetEntity specimen, bool handled = true)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(device);
            var ev = new AfterInteractEvent(SPlayer, uid, ToServer(specimen), SEntMan.GetCoordinates(TargetCoords), true);
            SEntMan.EventBus.RaiseLocalEvent(uid, ev);
            Assert.That(ev.Handled, Is.EqualTo(handled));
        });
    }

    private AudioComponent[] Sounds() => SEntMan.EntityQuery<AudioComponent>()
        .Where(a => a.FileName == ScanSound).ToArray();

    [TestCase("PlantAnalyzer", false)]
    [TestCase("PlantAnalyzer", true)]
    [TestCase("PlantSelector", false)]
    public async Task SuccessfulScanIsAudibleToInitiatorWithoutLocalPrediction(string devicePrototype, bool mounted)
    {
        var device = await PlaceInHands(devicePrototype, enableToggleable: false);
        if (mounted)
        {
            await Server.WaitAssertion(() =>
            {
                var module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(TargetCoords));
                Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(device),
                    PlantSelectorModuleComponent.SlotId, module, null), Is.True);
            });
        }

        var seed = await SpawnTarget("AloeSeeds");
        // Start on the server only: there is no locally predicted input to supply sound.
        await Scan(device, seed);
        await RunTicks(devicePrototype == "PlantSelector" ? 10 : 36);

        NetEntity soundNet = default;
        await Server.WaitAssertion(() =>
        {
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            if (devicePrototype == "PlantSelector")
                Assert.That(ui.IsUiOpen(ToServer(device), PlantSelectorUiKey.Key, SPlayer), Is.True);
            else
                Assert.That(ui.IsUiOpen(ToServer(device), PlantAnalyzerUiKey.Key, SPlayer), Is.True);

            Assert.That(Sounds(), Has.Length.EqualTo(1));
            var sound = Sounds().Single();
            Assert.That(sound.ExcludedEntity, Is.Null, "The server must never exclude the actor from this sound.");
            soundNet = SEntMan.GetNetEntity(sound.Owner);
        });

        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<AudioComponent>(ToClient(soundNet)), Is.True,
                "The authoritative sound must actually reach the initiator's client.");
            Assert.That(CEntMan.EntityQuery<AudioComponent>().Count(a => a.FileName == ScanSound), Is.EqualTo(1),
                "A successful scan is heard once, not again during prediction.");
        });

        // Mounted selector is a second view of an existing analyzer scan, not another scan.
        if (mounted)
        {
            await Client.WaitAssertion(() =>
            {
                Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(device), PlantAnalyzerUiKey.Key,
                    out var scan), Is.True);
                Assert.That(scan!.CanOpenSelector, Is.True);
                CUiSys.ClientSendUiMessage(ToClient(device), PlantAnalyzerUiKey.Key,
                    new SelectorOpenMessage(scan.Target, scan.GeneRevision));
            });
            await RunTicks(10);
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.System<SharedUserInterfaceSystem>().IsUiOpen(ToServer(device),
                    PlantSelectorUiKey.Key, SPlayer), Is.True);
                Assert.That(Sounds(), Has.Length.EqualTo(1));
                Assert.That(SEntMan.GetNetEntity(Sounds().Single().Owner), Is.EqualTo(soundNet));
            });
        }
    }

    [TestCase("PlantAnalyzer")]
    [TestCase("PlantSelector")]
    public async Task EmptyTrayDoesNotPlayCompletionSound(string devicePrototype)
    {
        var device = await PlaceInHands(devicePrototype, enableToggleable: false);
        var empty = await SpawnTarget("hydroponicsTray");
        await Scan(device, empty, handled: devicePrototype == "PlantAnalyzer");
        await RunTicks(36);
        await Server.WaitAssertion(() => Assert.That(Sounds(), Is.Empty));
    }

    [Test]
    public async Task CancelledAnalyzerScanDoesNotPlayCompletionSound()
    {
        var device = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(device, seed);
        await CancelDoAfters();
        await RunTicks(36);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Sounds(), Is.Empty);
            Assert.That(SEntMan.System<SharedUserInterfaceSystem>().IsUiOpen(ToServer(device),
                PlantAnalyzerUiKey.Key, SPlayer), Is.False);
        });
    }
}
