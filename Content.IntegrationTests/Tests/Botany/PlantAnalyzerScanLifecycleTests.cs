#nullable enable
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Interaction;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantAnalyzerScanLifecycleTests : InteractionTest
{
    private async Task StartScan(NetEntity device, NetEntity specimen)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(device);
            var target = ToServer(specimen);
            // Same native after-interact path used by a scanner click. The fixture
            // changes the target's actual container between start and completion.
            var ev = new AfterInteractEvent(SPlayer, uid, target,
                SEntMan.GetCoordinates(TargetCoords), true);
            SEntMan.EventBus.RaiseLocalEvent(uid, ev);
            Assert.That(ev.Handled, Is.True);
            Assert.That(ActiveDoAfters.Any(d => d.Args.Event is PlantAnalyzerDoAfterEvent), Is.True);
        });
    }

    private async Task AssertReading(NetEntity device, NetEntity? specimen)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(device);
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            var analyzer = SEntMan.GetComponent<PlantAnalyzerComponent>(uid);
            Assert.That(analyzer.Target, Is.EqualTo(specimen is { } target ? ToServer(target) : (EntityUid?)null));
            Assert.That(ui.IsUiOpen(uid, PlantAnalyzerUiKey.Key, SPlayer), Is.EqualTo(specimen.HasValue));
            Assert.That(SEntMan.System<ItemToggleSystem>().IsActivated(uid), Is.EqualTo(specimen.HasValue));
            if (specimen is { } visible)
            {
                Assert.That(ui.TryGetUiState<BotanyAnalyzerState>(uid, PlantAnalyzerUiKey.Key, out var state), Is.True);
                Assert.That(state!.Target, Is.EqualTo(visible));
                Assert.That(state.CanEdit, Is.True);
            }
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task ScanCompletionUsesActualContainerAccessNotJustDistance(bool priorReading, bool openedStorage)
    {
        var device = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        var old = await SpawnTarget("TomatoSeeds");
        var specimen = await SpawnTarget("AloeSeeds");
        var bag = await SpawnTarget("ClothingBackpack");
        if (priorReading)
        {
            await StartScan(device, old);
            await RunTicks(36);
            await AssertReading(device, old);
        }

        await StartScan(device, specimen);
        await Server.WaitAssertion(() =>
        {
            var seed = ToServer(specimen);
            var bagUid = ToServer(bag);
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.Insert(seed, containers.GetContainer(bagUid, StorageComponent.ContainerId)), Is.True);
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            if (openedStorage)
                ui.OpenUi(bagUid, StorageComponent.StorageUiKey.Key, SPlayer);
            var interact = SEntMan.System<SharedInteractionSystem>();
            // Native DoAfter tests geometry, not whether the seed's storage is open.
            // The test deliberately preserves exactly that geometry.
            Assert.That(interact.InRangeUnobstructed(SPlayer, seed), Is.True);
            Assert.That(interact.InRangeAndAccessible(SPlayer, seed), Is.EqualTo(openedStorage));
        });
        await RunTicks(36);
        await AssertReading(device, openedStorage ? specimen : priorReading ? old : null);

        // The rejected scan must not poison future scans or discard a valid prior
        // reading. Taking the seed back out and really clicking again must work.
        await Server.WaitAssertion(() => Assert.That(SEntMan.System<SharedContainerSystem>()
            .TryRemoveFromContainer(ToServer(specimen), force: true), Is.True));
        await RunTicks(5);
        await StartScan(device, specimen);
        await RunTicks(36);
        await AssertReading(device, specimen);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClosingOrTurningOffAnAnalyzerCancelsPendingRescan(bool toggleOff)
    {
        var device = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        var old = await SpawnTarget("TomatoSeeds");
        var specimen = await SpawnTarget("AloeSeeds");
        await StartScan(device, old);
        await RunTicks(36);
        await AssertReading(device, old);

        await StartScan(device, specimen);
        if (toggleOff)
        {
            // Actual deactivation API used by the item's activation verb.
            await Server.WaitAssertion(() => Assert.That(SEntMan.System<ItemToggleSystem>()
                .TryDeactivate(ToServer(device), user: SPlayer), Is.True));
        }
        else
        {
            Target = device;
            await CloseBui(PlantAnalyzerUiKey.Key);
        }
        await AssertReading(device, null);
        await RunTicks(45);
        await AssertReading(device, null); // The earlier click must not resurrect the closed UI.
        await StartScan(device, specimen);
        await RunTicks(36);
        await AssertReading(device, specimen);
    }
}
