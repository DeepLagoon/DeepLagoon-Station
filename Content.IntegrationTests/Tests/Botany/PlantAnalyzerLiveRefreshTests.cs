#nullable enable annotations

using System.Linq;
using System.Numerics;
using Content.Client.Botany.UI;
using Content.Client.Inventory;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.Components;
using Content.Shared.Input;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantAnalyzerLiveRefreshTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private NetEntity _analyzer;
    private NetEntity _tray;
    private NetEntity _plant;
    private EntityUid _bag;

    [TestCase("other-hand")]
    [TestCase("pocket")]
    [TestCase("open-backpack")]
    public async Task AccessibleOwnedSlotRefreshesReadingsButNeverGrantsEditing(string destination)
    {
        await PrepareScan();
        await PutAway(destination);
        await RunTicks(20);
        float expected = await DamagePlant();

        await Client.WaitAssertion(() =>
        {
            var reading = Read();
            Assert.That(reading.Growth!.Value.Health, Is.EqualTo(expected),
                "A still-open scan must continue updating when the same player carries the analyzer in an accessible slot.");
            Assert.That(Window().FindControl<BotanyMetricControl>("Health").FindControl<Label>("Value").Text,
                Is.EqualTo($"{expected:0.##} / {reading.Traits!.Value.Endurance:0.##}"));
            Assert.That(Heading(), Does.Not.Contain("Last scan").And.Not.Contain("Последний снимок"));
            Assert.That(reading.CanEdit, Is.False);
            Assert.That(reading.CanOpenSelector, Is.False);
            // Even a forged click using a current revision cannot capture a gene
            // or open the mounted selector without the active tool in hand.
            CUiSys.ClientSendUiMessage(ToClient(_analyzer), PlantAnalyzerUiKey.Key,
                new PlantGeneMessage(reading.Target, reading.GeneRevision, PlantGene.Endurance,
                    PlantGeneAction.Capture, 0));
            CUiSys.ClientSendUiMessage(ToClient(_analyzer), PlantAnalyzerUiKey.Key,
                new SelectorOpenMessage(reading.Target, reading.GeneRevision));
        });
        await RunTicks(20);
        await Server.WaitAssertion(() =>
        {
            var analyzer = ToServer(_analyzer);
            Assert.That(SEntMan.GetComponent<PlantAnalyzerComponent>(analyzer).Bank, Is.Empty);
            Assert.That(SEntMan.System<SharedUserInterfaceSystem>().IsUiOpen(analyzer,
                PlantSelectorUiKey.Key, SPlayer), Is.False);
        });
    }

    [TestCase("closed-backpack")]
    [TestCase("out-of-range")]
    [TestCase("other-owner")]
    public async Task InaccessibleReadingStaysFrozenAndExplicitlyMarked(string destination)
    {
        await PrepareScan();
        float previous = 0;
        await Client.WaitAssertion(() => previous = Read().Growth!.Value.Health);
        await PutAway(destination);
        await RunTicks(20);
        float actual = await DamagePlant();
        Assert.That(actual, Is.LessThan(previous));

        await Server.WaitAssertion(() =>
        {
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            if (!ui.IsUiOpen(ToServer(_analyzer), PlantAnalyzerUiKey.Key, SPlayer))
                return; // Normal UI closure is also a valid loss-of-access outcome.
            Assert.That(ui.TryGetUiState<BotanyAnalyzerState>(ToServer(_analyzer),
                PlantAnalyzerUiKey.Key, out var reading), Is.True);
            Assert.That(reading!.Growth!.Value.Health, Is.EqualTo(previous));
            Assert.That(reading.CanEdit, Is.False);
            Assert.That(reading.CanOpenSelector, Is.False);
        });
        await Client.WaitAssertion(() =>
        {
            if (!CEntMan.TryGetEntity(_analyzer, out var device) || device is not { } uid ||
                !CUiSys.IsUiOpen(uid, PlantAnalyzerUiKey.Key))
                return; // Never require an inaccessible item to remain in client PVS.
            Assert.That(Read().Growth!.Value.Health, Is.EqualTo(previous));
            Assert.That(Heading(), Does.Contain("Last scan").Or.Contain("Последний снимок"),
                "If the window remains open, it must tell the player that these readings are not live.");
        });

        if (destination == "out-of-range")
        {
            // Recover without rescanning: carrying the active device and coming
            // back into range must clear the stale marker and show current health.
            await Server.WaitAssertion(() =>
            {
                Transform.SetCoordinates(SPlayer, SEntMan.GetCoordinates(PlayerCoords));
                Assert.That(InteractSys.InRangeAndAccessible(SPlayer, ToServer(_plant)), Is.True);
            });
            await RunTicks(20);
            await Client.WaitAssertion(() =>
            {
                var resumed = Read();
                Assert.That(resumed.Growth!.Value.Health, Is.EqualTo(actual));
                Assert.That(resumed.CanEdit, Is.True);
                Assert.That(Heading(), Does.Not.Contain("Last scan").And.Not.Contain("Последний снимок"));
            });
        }
    }

    private async Task PrepareScan()
    {
        _tray = await SpawnTarget("hydroponicsTray");
        // Setup() removes surplus hands on the default fixture. Restore the second
        // human hand, uniform and backpack as ordinary starting equipment.
        await Server.WaitAssertion(() =>
        {
            var active = Hands.ActiveHand!;
            HandSys.AddHand(SPlayer, "analyzer-test-hand",
                active.Location == HandLocation.Left ? HandLocation.Right : HandLocation.Left, Hands);
            var position = SEntMan.GetCoordinates(PlayerCoords);
            var inventory = SEntMan.System<InventorySystem>();
            var uniform = SEntMan.SpawnEntity("ClothingUniformJumpsuitColorBlue", position);
            _bag = SEntMan.SpawnEntity("ClothingBackpack", position);
            Assert.That(inventory.TryEquip(SPlayer, uniform, "jumpsuit"), Is.True);
            Assert.That(inventory.TryEquip(SPlayer, _bag, "back"), Is.True);
        });
        await RunTicks(5);

        await PlaceInHands("TomatoSeeds");
        await ClientUse(_tray);
        await Server.WaitAssertion(() =>
        {
            var soil = SEntMan.GetComponent<PlantTrayComponent>(ToServer(_tray));
            Assert.That(soil.PlantEntity, Is.Not.Null);
            _plant = SEntMan.GetNetEntity(soil.PlantEntity!.Value);
            // Isolate live refresh from random aging, healing or atmospheric rolls.
            var holder = SEntMan.GetComponent<PlantHolderComponent>(ToServer(_plant));
            holder.NextUpdate = TimeSpan.MaxValue;
            SEntMan.Dirty(ToServer(_plant), holder);
        });

        _analyzer = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        await Server.WaitAssertion(() =>
        {
            var module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(TargetCoords));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(_analyzer),
                PlantSelectorModuleComponent.SlotId, module, SPlayer), Is.True);
        });
        await RunTicks(5);
        // Actual user input -> AfterInteract -> scan do-after -> BUI.
        await ClientUse(_tray);
        await RunTicks(36);
        var initialHealth = 0f;
        await Server.WaitAssertion(() => initialHealth = SEntMan.GetComponent<PlantHolderComponent>(ToServer(_plant)).Health);
        await Client.WaitAssertion(() =>
        {
            var initial = Read();
            Assert.That(initial.Target, Is.EqualTo(_plant));
            Assert.That(initial.Growth!.Value.Health, Is.EqualTo(initialHealth));
            Assert.That(initial.CanEdit, Is.True);
            Assert.That(initial.CanOpenSelector, Is.True);
            Assert.That(Window().Visible, Is.True);
        });
    }

    private async Task PutAway(string destination)
    {
        if (destination == "other-hand")
        {
            await PressKey(ContentKeyFunctions.SwapHands);
            await RunTicks(5);
            await Server.WaitAssertion(() =>
            {
                Assert.That(HandSys.IsHolding(SPlayer, ToServer(_analyzer)), Is.True);
                Assert.That(Hands.ActiveHandEntity, Is.Null);
            });
        }
        else if (destination == "pocket")
        {
            await Client.WaitPost(() => CEntMan.System<ClientInventorySystem>().UIInventoryActivate("pocket1"));
            await RunTicks(10);
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.System<InventorySystem>().TryGetSlotEntity(SPlayer, "pocket1",
                    out var item), Is.True);
                Assert.That(item, Is.EqualTo(ToServer(_analyzer)));
                Assert.That(Hands.ActiveHandEntity, Is.Null);
            });
        }
        else if (destination is "open-backpack" or "closed-backpack")
        {
            // Keep the storage accessible throughout the move. Putting the device
            // in a closed bag can remove it from client PVS and legitimately close
            // its window; opening that bag afterwards is not a continuous reading.
            var opened = destination == "open-backpack";
            if (opened)
            {
                await Client.WaitPost(() => CEntMan.System<ClientInventorySystem>().UIInventoryStorageActivate("back"));
                await RunTicks(10);
                await Server.WaitAssertion(() => Assert.That(SEntMan.System<SharedUserInterfaceSystem>()
                    .IsUiOpen(_bag, StorageComponent.StorageUiKey.Key, SPlayer), Is.True));
            }
            await Client.WaitPost(() => CEntMan.System<ClientInventorySystem>().UIInventoryActivate("back"));
            await RunTicks(10);
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.GetComponent<StorageComponent>(_bag).Container.ContainedEntities,
                    Does.Contain(ToServer(_analyzer)));
                Assert.That(Hands.ActiveHandEntity, Is.Null);
                var ui = SEntMan.System<SharedUserInterfaceSystem>();
                Assert.That(ui.IsUiOpen(_bag, StorageComponent.StorageUiKey.Key, SPlayer), Is.EqualTo(opened));
            });
        }
        else if (destination == "out-of-range")
        {
            await Server.WaitAssertion(() =>
            {
                Transform.SetCoordinates(SPlayer, SEntMan.GetCoordinates(PlayerCoords).Offset(new Vector2(5, 0)));
                Assert.That(InteractSys.InRangeAndAccessible(SPlayer, ToServer(_plant)), Is.False);
            });
        }
        else if (destination == "other-owner")
        {
            await Drop();
            await Server.WaitAssertion(() =>
            {
                var other = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(ToServer(_analyzer)).Coordinates);
                Assert.That(HandSys.TryPickupAnyHand(other, ToServer(_analyzer)), Is.True);
                Assert.That(HandSys.IsHolding(other, ToServer(_analyzer)), Is.True);
                Assert.That(HandSys.IsHolding(SPlayer, ToServer(_analyzer)), Is.False);
            });
        }
        else
            Assert.Fail("Unknown fixture destination.");
    }

    private async Task<float> DamagePlant()
    {
        var expected = 0f;
        await Server.WaitAssertion(() =>
        {
            SEntMan.System<PlantHolderSystem>().AdjustsHealth(ToServer(_plant), -17);
            expected = SEntMan.GetComponent<PlantHolderComponent>(ToServer(_plant)).Health;
        });
        await RunTicks(20);
        return expected;
    }

    private async Task ClientUse(NetEntity target)
    {
        Target = target;
        await PressKey(EngineKeyFunctions.Use, cursorEntity: target);
        await RunTicks(5);
    }

    private BotanyAnalyzerState Read()
    {
        Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(_analyzer), PlantAnalyzerUiKey.Key,
            out var reading), Is.True);
        return reading!;
    }

    private PlantAnalyzerWindow Window() => UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single();
    private string? Heading() => Window().FindControl<AnalyzerHeading>("PlantHeading").Text;
}
