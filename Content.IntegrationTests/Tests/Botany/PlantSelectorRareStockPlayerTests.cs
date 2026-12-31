#nullable enable annotations

using System.Linq;
using System.Numerics;
using System.Reflection;
using Robust.Client.UserInterface;
using Content.Client.Botany.UI;
using Content.Client.Verbs;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Botany.Systems;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Verbs;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorRareStockPlayerTests : InteractionTest
{
    [Test]
    public async Task PaidUniqueStudyLeavesWithdrawableRareBalanceButNotSpentResources()
    {
        var module = await SpawnTarget("PlantSelector");
        // Use the stocked bottle, not a pre-filled payment buffer.
        await PlaceInHands("UnstableMutagenChemistryBottle", enableToggleable: false);
        await ClientUse(module);
        await Drop();
        await AssertStock(module, 0, 0, 3000);

        // These beakers model the product of the expensive rare-crop processing
        // routes tested separately. The module itself is never directly filled.
        await DepositRare(module, "DLAurelin", 3125);
        await DepositRare(module, "DLFangsap", 3275);
        await AssertStock(module, 3125, 3275, 3000);
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(module);
            var examined = new ExaminedEvent(new FormattedMessage(), uid, SPlayer, true, true);
            SEntMan.EventBus.RaiseLocalEvent(uid, examined);
            var actual = examined.GetTotalMessage().ToString();
            Assert.That(actual, Does.Contain(Loc.GetString("plant-selector-unique-stock-examine",
                ("aurelin", FixedPoint2.FromCents(3125)), ("fangsap", FixedPoint2.FromCents(3275)),
                ("bumanin", FixedPoint2.Zero), ("volume", FixedPoint2.New(64)), ("capacity", FixedPoint2.New(180)))));
        });

        var tray = await SpawnTarget("hydroponicsTray");
        await PlaceInHands("TomatoSeeds", enableToggleable: false);
        await ClientUse(tray);
        await Pickup(module, deleteHeld: false);
        await ClientUse(tray); // The same scan must not pour rare chemicals into soil.
        await RunTicks(12);
        await AssertStock(module, 3125, 3275, 3000);
        await Client.WaitAssertion(() =>
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(module), PlantSelectorUiKey.Key,
                out var scan), Is.True));
        await CloseSelector(module);

        var seed = await SpawnTarget("TomatoSeeds");
        await ClientUse(seed);
        await RunTicks(12);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(module), PlantSelectorUiKey.Key,
                out var scan), Is.True);
            Assert.That(scan!.Owned, Does.Not.Contain("unique-selfharvest"));
        });
        // Use the actual window button; no forged purchase messages, direct
        // ticket/debit calls or writes to the acquired-node set.
        SelectorGenomeMapControl map = default!;
        Vector2 click = default;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(module), PlantSelectorUiKey.Key,
                out var state), Is.True);
            var window = GetWindow<PlantSelectorWindow>();
            map = GetControlFromField<SelectorGenomeMapControl>("_map", window);
            map.ResetView();
            var node = state!.Nodes.Single(n => n.Id == "unique-selfharvest");
            click = (Vector2)typeof(SelectorGenomeMapControl).GetMethod("Screen", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(map, [SelectorGenomeMapControl.FromPolar(node.AngleTenths, node.Radius)])!;
        });
        foreach (var input in new[] { BoundKeyState.Down, BoundKeyState.Up })
        {
            var screen = new ScreenCoordinates(map.GlobalPixelPosition + click, map.Window?.Id ?? default);
            await Client.DoGuiEvent(map, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                input, screen, false, click / map.UIScale, click));
            await RunTicks(1);
        }
        await ClickControl<PlantSelectorWindow, Button>("_uniqueStudy");
        await RunTicks(12);
        await AssertStock(module, 125, 275, 3000);
        await Server.WaitAssertion(() =>
        {
            var packet = SEntMan.GetComponent<SeedComponent>(ToServer(seed));
            var state = SEntMan.GetComponent<PlantSelectorStateComponent>(packet.PlantData!.Value);
            Assert.That(state.OwnedNodes, Does.Contain("unique-selfharvest"));
        });
        await CloseSelector(module);

        var beaker = await SpawnTarget("Beaker");
        var verb = await FindWithdrawal(beaker);
        Assert.That(verb, Is.Not.Null, "A loaded held module must offer the explicit return into an ordinary container.");
        await Client.WaitPost(() => Client.System<VerbSystem>().ExecuteVerb(beaker, verb!));
        await RunTicks(10);
        await AssertStock(module, 0, 0, 3000);
        await Server.WaitAssertion(() =>
        {
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(ToServer(beaker), "beaker", out _, out var returned), Is.True);
            Assert.That(returned!.Volume, Is.EqualTo(FixedPoint2.New(4)));
            Assert.That(returned.GetTotalPrototypeQuantity("DLAurelin"), Is.EqualTo(FixedPoint2.FromCents(125)));
            Assert.That(returned.GetTotalPrototypeQuantity("DLFangsap"), Is.EqualTo(FixedPoint2.FromCents(275)));
            Assert.That(returned.GetTotalPrototypeQuantity("UnstableMutagen"), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(
                SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData!.Value).OwnedNodes,
                Does.Contain("unique-selfharvest"));
        });
        Assert.That(await FindWithdrawal(beaker), Is.Null, "No repeat/refund after the physical rare reservoir empties.");
        // Replay the old actual menu result: the server must regenerate it.
        await Client.WaitPost(() => Client.System<VerbSystem>().ExecuteVerb(beaker, verb!));
        await RunTicks(10);
        await AssertStock(module, 0, 0, 3000);
    }

    private async Task DepositRare(NetEntity module, string reagent, int cents)
    {
        var vessel = await PlaceInHands("Beaker", enableToggleable: false);
        await Server.WaitAssertion(() =>
        {
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(ToServer(vessel), "beaker", out var sol, out _), Is.True);
            Assert.That(solutions.TryAddReagent(sol!.Value, reagent, FixedPoint2.FromCents(cents)), Is.True);
        });
        // A normal beaker pours 30 u per click. Both real clicks together transfer
        // the fractional remainder, with no manufactured amounts in the selector.
        await ClientUse(module);
        await ClientUse(module);
        await Drop();
    }

    private async Task AssertStock(NetEntity module, int aurelin, int fangsap, int mutagen)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(module);
            Assert.That(SEntMan.System<SharedSolutionContainerSystem>()
                .TryGetSolution(uid, "selectorUniqueResources", out _, out var stock), Is.True);
            Assert.That(stock!.MaxVolume, Is.EqualTo(FixedPoint2.New(180)));
            Assert.That(stock.Volume.Value, Is.EqualTo(aurelin + fangsap));
            Assert.That(stock.GetTotalPrototypeQuantity("DLAurelin").Value, Is.EqualTo(aurelin));
            Assert.That(stock.GetTotalPrototypeQuantity("DLFangsap").Value, Is.EqualTo(fangsap));
            Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(uid, out var stored), Is.True);
            Assert.That(stored, Is.EqualTo(new BigInteger(mutagen)));
        });
    }

    private async Task CloseSelector(NetEntity module)
    {
        Target = module;
        await CloseBui(PlantSelectorUiKey.Key);
    }

    private async Task<AlternativeVerb?> FindWithdrawal(NetEntity target)
    {
        var sys = Client.System<VerbSystem>();
        string label = string.Empty;
        await Server.WaitAssertion(() => label = Loc.GetString("plant-selector-unique-withdraw-verb"));
        VerbsResponseEvent? message = null;
        void OnResponse(VerbsResponseEvent reply)
        {
            if (reply.Entity == target)
                message = reply;
        }
        try
        {
            await Client.WaitPost(() =>
            {
                sys.OnVerbsResponse += OnResponse;
                sys.GetVerbs(target, CPlayer, [typeof(AlternativeVerb)], out _, false);
            });
            for (var i = 0; i < 15 && message == null; i++)
                await RunTicks(5);
            Assert.That(message, Is.Not.Null, "No server response to a real context-menu query.");
            return message!.Verbs?.OfType<AlternativeVerb>().SingleOrDefault(v => v.Text == label);
        }
        finally
        {
            await Client.WaitPost(() => sys.OnVerbsResponse -= OnResponse);
        }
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
