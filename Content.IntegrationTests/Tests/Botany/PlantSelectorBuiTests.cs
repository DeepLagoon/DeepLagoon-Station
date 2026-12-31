using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Client.Botany.UI;
using Content.IntegrationTests.Tests.Interaction;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Content.Server.Botany.Systems;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Client.GameObjects;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorBuiTests : InteractionTest
{
    private static readonly FixedPoint2 InitialStock = FixedPoint2.FromCents(3025);

    private async Task Scan(NetEntity device, NetEntity specimen, int ticks)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(device);
            var ev = new AfterInteractEvent(SPlayer, uid, ToServer(specimen), SEntMan.GetCoordinates(TargetCoords), true);
            SEntMan.EventBus.RaiseLocalEvent(uid, ev);
            Assert.That(ev.Handled, Is.True);
        });
        await RunTicks(ticks);
    }

    private async Task<NetEntity> Deposit(NetEntity host, FixedPoint2? stock = null)
    {
        var amount = stock ?? InitialStock;
        var beaker = await PlaceInHands(stock.HasValue ? "BluespaceBeaker" : "Beaker", enableToggleable: false);
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(beaker);
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(uid, "beaker", out var solution, out _), Is.True);
            Assert.That(solutions.TryAddReagent(solution!.Value, "UnstableMutagen", amount), Is.True);
            var payment = SEntMan.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryDeposit(SPlayer, ToServer(host), uid, out var moved), Is.True);
            Assert.That(moved, Is.EqualTo(amount));
            Assert.That(solutions.TryGetSolution(uid, "beaker", out _, out var emptied), Is.True);
            Assert.That(emptied!.Volume, Is.EqualTo(FixedPoint2.Zero));
        });
        await Drop();
        await Pickup(host, deleteHeld: false);
        return beaker;
    }

    // Manually echo the exact quote intent; authentic server-side ticket setup is routed
    // through the real BUI. The client window model has no pending local click in this test.
    private async Task<(SelectorPlanMessage Confirm, BigInteger Cost, string Node)> Purchase(NetEntity host)
    {
        SelectorPlanMessage confirmation = default!;
        BigInteger amount = 0;
        string learned = string.Empty;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(host), PlantSelectorUiKey.Key,
                out var state), Is.True);
            Assert.That(state!.StoredMutagenCents, Is.EqualTo(InitialStock.Value.ToString(CultureInfo.InvariantCulture)));
            Assert.That(state.AvailableMutagen, Is.EqualTo("30"));
            Assert.That(state.CanPurchase, Is.True);
            var map = state.ToMap();
            var edge = map.Edges.First(e => e.From == "root" || e.To == "root");
            learned = edge.From == "root" ? edge.To : edge.From;
            var plan = new[] { learned };
            var quote = GenomePurchase.QuotePlan(map, new HashSet<string>(state.Owned), plan, 30);
            Assert.That(quote.Accepted, Is.True);
            amount = quote.Cost;
            var expected = quote.Cost.ToString(CultureInfo.InvariantCulture);
            CUiSys.ClientSendUiMessage(ToClient(host), PlantSelectorUiKey.Key,
                new SelectorPlanMessage(1, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                    state.Revision, plan, null, plan, expected, false, state.StateVersion));
            confirmation = new SelectorPlanMessage(1, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                state.Revision, plan, null, plan, expected, true, state.StateVersion);
        });
        await RunTicks(6);
        await Client.WaitAssertion(() =>
            CUiSys.ClientSendUiMessage(ToClient(host), PlantSelectorUiKey.Key, confirmation));
        await RunTicks(12);
        return (confirmation, amount, learned);
    }

    [Test]
    public async Task EmptyModuleDisplaysZeroAndForgedConfirmCannotEditSeed()
    {
        var device = await PlaceInHands("PlantSelector", enableToggleable: false);
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(device, seed, 10);

        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device), PlantSelectorUiKey.Key,
                out var state), Is.True);
            Assert.That(state!.Target, Is.EqualTo(seed));
            Assert.That(state.SpeciesId, Is.EqualTo("AloePlants"));
            Assert.That(state.Owned, Is.EquivalentTo(new[] { "root" }));
            Assert.That(state.PaymentAvailable, Is.True);
            Assert.That(state.AvailableMutagen, Is.EqualTo("0"));
            Assert.That(state.StoredMutagenCents, Is.EqualTo("0"));
            var edge = state.Edges.First(e => e.From == "root" || e.To == "root");
            var adjacent = edge.From == "root" ? edge.To : edge.From;
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key,
                new SelectorPlanMessage(1, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                    state.Revision, new[] { adjacent }, null, new[] { adjacent }, "0", true, state.StateVersion));
        });
        await RunTicks(6);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData, Is.Null));

        await Drop();
        await RunTicks(40);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.System<SharedUserInterfaceSystem>().IsUiOpen(ToServer(device), PlantSelectorUiKey.Key, SPlayer), Is.False));
    }

    [Test]
    public async Task RealStandaloneStockPaysOnceAndReturnsExactFractionalRemainder()
    {
        var device = await SpawnTarget("PlantSelector");
        var beaker = await Deposit(device);
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(device, seed, 10);
        var (confirmation, cost, node) = await Purchase(device);
        var remaining = InitialStock - FixedPoint2.New((int)cost);

        await Server.WaitAssertion(() =>
        {
            var payment = SEntMan.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryReadStoredExact(ToServer(device), out var stored), Is.True);
            Assert.That(stored, Is.EqualTo(new BigInteger(remaining.Value)));
            var snapshot = SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData;
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(snapshot!.Value).OwnedNodes,
                Is.EquivalentTo(new[] { "root", node }));
        });

        await Client.WaitAssertion(() =>
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key, confirmation));
        await RunTicks(6);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(ToServer(device), out var stored), Is.True);
            Assert.That(stored, Is.EqualTo(new BigInteger(remaining.Value)));
        });

        await Drop();
        await Pickup(beaker, deleteHeld: false);
        await Server.WaitAssertion(() =>
        {
            var payment = SEntMan.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryWithdraw(SPlayer, ToServer(device), ToServer(beaker), out var returned), Is.True);
            Assert.That(returned, Is.EqualTo(remaining));
            Assert.That(payment.TryReadStoredExact(ToServer(device), out var stored), Is.True);
            Assert.That(stored, Is.EqualTo(BigInteger.Zero));
            Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(ToServer(beaker), "beaker",
                out _, out var solution), Is.True);
            Assert.That(solution!.Volume, Is.EqualTo(remaining));
        });
    }

    [Test]
    public async Task FullWidthAnalyzerOpensMountedSelectorWithoutMovingAnalyzer()
    {
        var analyzer = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        await Server.WaitAssertion(() =>
        {
            var module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(analyzer),
                PlantSelectorModuleComponent.SlotId, module, null), Is.True);
        });
        var sample = await SpawnTarget("AloeSeeds");
        float originalScale = 0;
        bool originalAutoScaling = false;
        await Client.WaitAssertion(() =>
        {
            var cfg = Client.ResolveDependency<Robust.Shared.Configuration.IConfigurationManager>();
            originalScale = cfg.GetCVar(Robust.Shared.CVars.DisplayUIScale);
            originalAutoScaling = UiMan.RootControl.DisableAutoScaling;
            UiMan.RootControl.DisableAutoScaling = true;
            cfg.SetCVar(Robust.Shared.CVars.DisplayUIScale, MathF.Max(1f, UiMan.WindowRoot.PixelWidth / 740f));
        });
        try
        {
            await RunTicks(5);
            await Scan(analyzer, sample, 36);
            PlantAnalyzerWindow instrument = default!;
            PlantSelectorWindow selector = default!;
            await Client.WaitAssertion(() =>
            {
                instrument = UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single();
                Assert.That(UiMan.WindowRoot.Width, Is.LessThan(796f));
                Assert.That(instrument.Width, Is.EqualTo(UiMan.WindowRoot.Width).Within(0.1f));
                LayoutContainer.SetPosition(instrument, Vector2.Zero);
                Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                    PlantAnalyzerUiKey.Key, out var scan), Is.True);
                CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                    new SelectorOpenMessage(scan!.Target, scan.GeneRevision));
            });
            await RunTicks(5);
            await Client.WaitAssertion(() =>
            {
                selector = UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single();
                Assert.That(instrument.Position.X, Is.Zero.Within(0.1f), "Opening the selector never moves the analyzer.");
                Assert.That(instrument.Position.Y, Is.Zero.Within(0.1f));
                Assert.That(selector.Position.X, Is.GreaterThanOrEqualTo(-0.1f));
                Assert.That(selector.Position.X + selector.Width, Is.LessThanOrEqualTo(UiMan.WindowRoot.Width + 0.1f));
                // On narrow screens the two ordinary windows may overlap until
                // the player freely moves one of them.
                LayoutContainer.SetPosition(selector, new Vector2(-85, 100));
            });
            await RunTicks(5);
            await Client.WaitAssertion(() =>
            {
                Assert.That(instrument.Position, Is.EqualTo(Vector2.Zero));
                Assert.That(selector.Position, Is.EqualTo(new Vector2(-85, 100)));
            });
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                UiMan.RootControl.DisableAutoScaling = originalAutoScaling;
                Client.ResolveDependency<Robust.Shared.Configuration.IConfigurationManager>()
                    .SetCVar(Robust.Shared.CVars.DisplayUIScale, originalScale);
            });
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MountedSelectorMovesIndependentlyAndGeneDrawerFollowsOnlyAnalyzer(bool openDrawerFirst)
    {
        var analyzer = await PlaceInHands("PlantAnalyzer", enableToggleable: false);
        EntityUid module = default;
        await Server.WaitAssertion(() =>
        {
            module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(analyzer),
                PlantSelectorModuleComponent.SlotId, module, null), Is.True);
        });
        var sample = await SpawnTarget("AloeSeeds");
        await Scan(analyzer, sample, 36);
        PlantAnalyzerWindow instrument = default!;
        AnalyzerGeneDrawer drawer = default!;
        PlantSelectorWindow selector = default!;
        Vector2 analyzerPosition = default;
        Vector2 selectorPosition = default;
        Vector2 drawerOffset = default;
        await Client.WaitAssertion(() =>
        {
            instrument = UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single();
            drawer = UiMan.WindowRoot.Children.OfType<AnalyzerGeneDrawer>().Single();
        });
        if (openDrawerFirst)
            await Toggle();
        await Client.WaitAssertion(() =>
        {
            analyzerPosition = instrument.Position;
            drawerOffset = drawer.Position - analyzerPosition;
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var scan), Is.True);
            Assert.That(scan!.CanOpenSelector, Is.True);
            CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                new SelectorOpenMessage(scan.Target, scan.GeneRevision));
        });
        await RunTicks(5);
        await Client.WaitAssertion(() =>
        {
            selector = UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single();
            AssertPosition(instrument, analyzerPosition);
            AssertPosition(drawer, analyzerPosition + drawerOffset);
            Assert.That(drawer.Expanded, Is.EqualTo(openDrawerFirst));
            Assert.That(instrument.Resizable, Is.False);
            Assert.That(selector.Resizable, Is.True);
            // Put the independently movable selector beyond an edge.
            selectorPosition = new Vector2(-95, 35);
            LayoutContainer.SetPosition(selector, selectorPosition);
        });
        await RunTicks(5);
        await Client.WaitAssertion(() =>
        {
            AssertPosition(selector, selectorPosition);
            AssertPosition(instrument, analyzerPosition);
            AssertPosition(drawer, analyzerPosition + drawerOffset);
        });

        if (!openDrawerFirst)
            await Toggle();
        await Client.WaitAssertion(() =>
        {
            Assert.That(drawer.Expanded, Is.True);
            Assert.That(selector.Position, Is.EqualTo(selectorPosition), "Revealing the drawer never moves the selector.");
            analyzerPosition = new Vector2(-45, UiMan.WindowRoot.Height - 40f);
            drawerOffset = drawer.Position - instrument.Position;
            LayoutContainer.SetPosition(instrument, analyzerPosition);
        });
        await RunTicks(5);
        await Client.WaitAssertion(CheckPositions);
        await Client.WaitPost(() => LayoutContainer.SetPosition(selector,
            selectorPosition = new Vector2(UiMan.WindowRoot.Width - 80f, -100f)));
        await RunTicks(5);
        await Client.WaitAssertion(CheckPositions);

        // A server-side scan update on the same target must not recenter or
        // recreate either window. Their server-side mounted session is intact.
        var priorRevision = 0u;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var scan), Is.True);
            priorRevision = scan!.GeneRevision;
        });
        await Scan(analyzer, sample, 36);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var scan), Is.True);
            Assert.That(scan!.GeneRevision, Is.GreaterThan(priorRevision));
            Assert.That(UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single(), Is.SameAs(instrument));
            Assert.That(UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single(), Is.SameAs(selector));
            CheckPositions();
        });

        // Closing the mounted selector still closes only its own BUI, and
        // reopening creates one window, without moving the open analyzer/bank.
        var closed = selector;
        await Client.WaitPost(() => closed.Close());
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(closed.Parent, Is.Null);
            Assert.That(instrument.Parent, Is.Not.Null);
            AssertPosition(instrument, analyzerPosition);
            AssertPosition(drawer, analyzerPosition + drawerOffset);
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var scan), Is.True);
            CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                new SelectorOpenMessage(scan!.Target, scan.GeneRevision));
        });
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            selector = UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single();
            Assert.That(selector, Is.Not.SameAs(closed));
            AssertPosition(instrument, analyzerPosition);
            AssertPosition(drawer, analyzerPosition + drawerOffset);
        });

        // Closing the analyzer still ends the mounted session and removes its
        // bank. Independent positioning does not grant independent server access.
        var oldAnalyzer = instrument;
        var oldDrawer = drawer;
        var oldSelector = selector;
        await Client.WaitPost(() => instrument.Close());
        // The server validates mounted selector sessions on a 0.5-second
        // cadence, then the authoritative close travels back to the client.
        // Wait for that real event, not an arbitrary number of frame updates.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await RunTicks(15);
            var serverClosed = false;
            var clientClosed = false;
            await Server.WaitAssertion(() => serverClosed = !SEntMan.System<SharedUserInterfaceSystem>()
                .IsUiOpen(ToServer(analyzer), PlantSelectorUiKey.Key, SPlayer));
            await Client.WaitAssertion(() => clientClosed = oldSelector.Parent == null);
            if (serverClosed && clientClosed)
                break;
        }
        await Server.WaitAssertion(() => Assert.That(SEntMan.System<SharedUserInterfaceSystem>()
            .IsUiOpen(ToServer(analyzer), PlantSelectorUiKey.Key, SPlayer), Is.False));
        await Client.WaitAssertion(() =>
        {
            Assert.That(oldAnalyzer.Parent, Is.Null);
            Assert.That(oldDrawer.Parent, Is.Null);
            Assert.That(oldSelector.Parent, Is.Null);
        });
        await Scan(analyzer, sample, 36);
        await Client.WaitAssertion(() =>
        {
            instrument = UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single();
            Assert.That(instrument, Is.Not.SameAs(oldAnalyzer));
            drawer = UiMan.WindowRoot.Children.OfType<AnalyzerGeneDrawer>().Single();
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var scan), Is.True);
            CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                new SelectorOpenMessage(scan!.Target, scan.GeneRevision));
        });
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            selector = UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single();
            Assert.That(selector, Is.Not.SameAs(oldSelector));
        });

        // Ejection closes the mounted BUI on the same owner but not the analyzer.
        // A standalone selector then opens as a separate entity BUI.
        await Server.WaitAssertion(() => Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(
            ToServer(analyzer), PlantSelectorModuleComponent.SlotId, null, out _), Is.True));
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(selector.Parent, Is.Null);
            Assert.That(instrument.Parent, Is.Not.Null);
        });
        await Drop();
        await Server.WaitAssertion(() => Assert.That(HandSys.TryPickup(SPlayer, module), Is.True));
        await RunTicks(5);
        NetEntity standalone = default;
        await Server.WaitAssertion(() => standalone = SEntMan.GetNetEntity(module));
        await Scan(standalone, sample, 10);
        var independent = new Vector2(-95, 35);
        await Client.WaitAssertion(() =>
        {
            selector = UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single();
            Assert.That(CUiSys.IsUiOpen(ToClient(standalone), PlantSelectorUiKey.Key), Is.True);
            LayoutContainer.SetPosition(selector, independent);
        });
        await RunTicks(5);
        await Client.WaitAssertion(() => AssertPosition(selector, independent));

        static void AssertPosition(Control control, Vector2 expected)
        {
            Assert.That(Vector2.Distance(control.Position, expected), Is.LessThan(0.1f));
        }

        void CheckPositions()
        {
            Assert.That(instrument.Position.X, Is.EqualTo(analyzerPosition.X).Within(0.1f));
            Assert.That(instrument.Position.Y, Is.EqualTo(analyzerPosition.Y).Within(0.1f));
            Assert.That(selector.Position.X, Is.EqualTo(selectorPosition.X).Within(0.1f));
            Assert.That(selector.Position.Y, Is.EqualTo(selectorPosition.Y).Within(0.1f));
            Assert.That(drawer.Position.X, Is.EqualTo(analyzerPosition.X + drawerOffset.X).Within(0.1f));
            Assert.That(drawer.Position.Y, Is.EqualTo(analyzerPosition.Y + drawerOffset.Y).Within(0.1f));
            Assert.That(MathF.Min(MathF.Abs(drawer.Position.X + drawer.Width - instrument.Position.X),
                MathF.Abs(instrument.Position.X + instrument.Width - drawer.Position.X)), Is.LessThan(0.1f));
        }

        async Task Toggle()
        {
            Button button = default!;
            Robust.Shared.Map.ScreenCoordinates point = default;
            await Client.WaitAssertion(() =>
            {
                button = drawer.FindControl<Button>("Toggle");
                point = new Robust.Shared.Map.ScreenCoordinates(button.GlobalPixelPosition + button.PixelSize / 2f,
                    button.Window?.Id ?? default);
            });
            foreach (var key in new[] { BoundKeyState.Down, BoundKeyState.Up })
                await Client.DoGuiEvent(button, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                    key, point, default, Vector2.Zero, Vector2.Zero));
            await RunTicks(5);
        }
    }

    [Test]
    public async Task MountedSelectorPaysFromModuleAndPreservesAnalyzerOnCommitAndEject()
    {
        var analyzer = await SpawnTarget("PlantAnalyzer");
        EntityUid module = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(TargetCoords));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(analyzer),
                PlantSelectorModuleComponent.SlotId, module, null), Is.True);
        });
        await Deposit(analyzer);
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(analyzer, seed, 36);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                out var scan), Is.True);
            Assert.That(scan!.CanOpenSelector, Is.True);
            CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                new SelectorOpenMessage(scan.Target, scan.GeneRevision));
        });
        await RunTicks(10);
        PlantAnalyzerWindow instrument = default!;
        PlantSelectorWindow selector = default!;
        var analyzerPosition = new Vector2(-40, 35);
        var selectorPosition = new Vector2(150, -30);
        await Client.WaitAssertion(() =>
        {
            instrument = UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single();
            selector = UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single();
            LayoutContainer.SetPosition(instrument, analyzerPosition);
            LayoutContainer.SetPosition(selector, selectorPosition);
        });
        await RunTicks(5);
        var (_, cost, node) = await Purchase(analyzer);
        await Client.WaitAssertion(() =>
        {
            Assert.That(UiMan.WindowRoot.Children.OfType<PlantAnalyzerWindow>().Single(), Is.SameAs(instrument));
            Assert.That(UiMan.WindowRoot.Children.OfType<PlantSelectorWindow>().Single(), Is.SameAs(selector));
            Assert.That(Vector2.Distance(instrument.Position, analyzerPosition), Is.LessThan(0.1f));
            Assert.That(Vector2.Distance(selector.Position, selectorPosition), Is.LessThan(0.1f));
        });
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(analyzer);
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            var payment = SEntMan.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryReadStoredExact(module, out var stored), Is.True);
            Assert.That(stored, Is.EqualTo(new BigInteger((InitialStock - FixedPoint2.New((int)cost)).Value)));
            Assert.That(payment.TryReadStoredExact(uid, out _), Is.False); // never analyzer's stock
            var snapshot = SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData;
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(snapshot!.Value).OwnedNodes,
                Does.Contain(node));
            Assert.That(SEntMan.GetComponent<PlantAnalyzerComponent>(uid).Plant, Is.EqualTo(snapshot));
            Assert.That(ui.IsUiOpen(uid, PlantAnalyzerUiKey.Key, SPlayer), Is.True);
            Assert.That(ui.IsUiOpen(uid, PlantSelectorUiKey.Key, SPlayer), Is.True);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(uid,
                PlantSelectorModuleComponent.SlotId, null, out _), Is.True);
            Assert.That(ui.IsUiOpen(uid, PlantSelectorUiKey.Key, SPlayer), Is.False);
            Assert.That(ui.IsUiOpen(uid, PlantAnalyzerUiKey.Key, SPlayer), Is.True);
        });
    }

    [Test]
    public async Task UnfundedUniqueStudyReportsExactMissingRareReagentWithoutDebiting()
    {
        var device = await PlaceInHands("PlantSelector", enableToggleable: false);
        var seed = await SpawnTarget("AloeSeeds");
        string expected = string.Empty;
        await Server.WaitAssertion(() =>
        {
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(ToServer(device), "selectorUniqueResources", out var sol, out _), Is.True);
            Assert.That(solutions.TryAddReagent(sol!.Value, "DLAurelin", FixedPoint2.New(30)), Is.True);
            Assert.That(solutions.TryAddReagent(sol.Value, "DLFangsap", FixedPoint2.FromCents(2975)), Is.True);
            var name = Server.ResolveDependency<Robust.Shared.Prototypes.IPrototypeManager>()
                .Index<Content.Shared.Chemistry.Reagent.ReagentPrototype>("DLFangsap").LocalizedName;
            expected = Robust.Shared.Localization.Loc.GetString("plant-selector-unique-missing", ("name", name), ("amount", "0.25"));
        });
        await Scan(device, seed, 10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device), PlantSelectorUiKey.Key,
                out var state), Is.True);
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key, new SelectorUniqueStudyMessage(
                state!.SessionId, state.StateVersion, state.Revision, "unique-selfharvest"));
        });
        await RunTicks(8);
        await Client.WaitAssertion(() => Assert.That(CEntMan.System<Content.Client.Popups.PopupSystem>()
            .CursorLabels.Any(label => label.Text == expected), Is.True));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData, Is.Null);
            Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(ToServer(device),
                "selectorUniqueResources", out _, out var stock), Is.True);
            Assert.That(stock!.Volume, Is.EqualTo(FixedPoint2.FromCents(5975)));
        });
    }

    [Test]
    public async Task UniquePurchaseUsesConfiguredQuoteAndRejectsStaleVersion()
    {
        // The interaction fixture can recycle a pair, so the current round's
        // immutable price snapshot may already exist. Verify that a prototype
        // reload alone preserves the current round and a new round adopts it.
        const string priceOverride = """
            - type: selectorUniqueRule
              id: TestAloeUniquePrice
              species: AloePlants
              property: selfharvest
              costCents:
                DLAurelin: 3125
                DLFangsap: 3000
            """;
        try
        {
            await Server.WaitAssertion(() =>
            {
                var prototypes = Server.ResolveDependency<Robust.Shared.Prototypes.IPrototypeManager>();
                var maps = SEntMan.System<PlantSelectorMapSystem>();
                int QuoteAurelin()
                {
                    Assert.That(maps.TryGetMap("AloePlants", out var map), Is.True);
                    var view = GenomePurchaseGate.TryCreateView(map!, 1, null, null, null, null)!;
                    return maps.QuoteUnique(view, new(view.Identity, ["unique-selfharvest"], null))!
                        .CostCents["DLAurelin"];
                }

                Assert.That(QuoteAurelin(), Is.EqualTo(3000));
                var changed = new Dictionary<Type, HashSet<string>>();
                prototypes.LoadString(priceOverride, changed: changed);
                prototypes.ReloadPrototypes(changed);
                Assert.That(prototypes.Index<SelectorUniqueRulePrototype>("TestAloeUniquePrice")
                    .CostCents["DLAurelin"], Is.EqualTo(3125), "The prototype reload itself must succeed.");
                Assert.That(QuoteAurelin(), Is.EqualTo(3000), "The current round's quoted price must remain frozen.");
                maps.BeginRound("selector-configured-price-test");
                Assert.That(QuoteAurelin(), Is.EqualTo(3125), "The next round must use the configured price.");
            });
            var device = await PlaceInHands("PlantSelector", enableToggleable: false);
            var seed = await SpawnTarget("AloeSeeds");
            await Server.WaitAssertion(() =>
            {
                var solutions = SEntMan.System<SharedSolutionContainerSystem>();
                Assert.That(solutions.TryGetSolution(ToServer(device), "selectorUniqueResources", out var sol, out _), Is.True);
                Assert.That(solutions.TryAddReagent(sol!.Value, "DLAurelin", FixedPoint2.FromCents(3125)), Is.True);
                Assert.That(solutions.TryAddReagent(sol.Value, "DLFangsap", FixedPoint2.New(30)), Is.True);
            });
            await Scan(device, seed, 10);
            SelectorUniqueStudyMessage fresh = default!;
            await Client.WaitAssertion(() =>
            {
                Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device), PlantSelectorUiKey.Key,
                    out var state), Is.True);
                const string leaf = "unique-selfharvest";
                Assert.That(state!.UniquePrices.Where(p => p.NodeId == leaf), Is.EquivalentTo(new[]
                {
                    new SelectorUniquePriceWire(leaf, "DLAurelin", 3125),
                    new SelectorUniquePriceWire(leaf, "DLFangsap", 3000),
                }));
                fresh = new SelectorUniqueStudyMessage(state.SessionId, state.StateVersion, state.Revision, leaf);
                CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key,
                    new SelectorUniqueStudyMessage(state.SessionId, state.StateVersion - 1, state.Revision, leaf));
            });
            await RunTicks(8);
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData, Is.Null);
                Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(ToServer(device),
                    "selectorUniqueResources", out _, out var stock), Is.True);
                Assert.That(stock!.Volume.Value, Is.EqualTo(6125));
            });
            await Client.WaitAssertion(() => CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key, fresh));
            await RunTicks(12);
            await Server.WaitAssertion(() =>
            {
                var snapshot = SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData;
                Assert.That(snapshot, Is.Not.Null);
                Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(snapshot!.Value).OwnedNodes,
                    Does.Contain("unique-selfharvest"));
                Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(ToServer(device),
                    "selectorUniqueResources", out _, out var stock), Is.True);
                Assert.That(stock!.Volume.Value, Is.Zero);
            });
            await Client.WaitAssertion(() => CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key, fresh));
            await RunTicks(8);
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(ToServer(device),
                    "selectorUniqueResources", out _, out var stock), Is.True);
                Assert.That(stock!.Volume.Value, Is.Zero);
            });
        }
        finally
        {
            // InteractionTest returns its pair to the pool; don't leak the
            // temporary override or cached prices into unrelated tests.
            await Server.WaitAssertion(() =>
            {
                var prototypes = Server.ResolveDependency<Robust.Shared.Prototypes.IPrototypeManager>();
                prototypes.RemoveString(priceOverride);
                SEntMan.System<PlantSelectorMapSystem>().BeginRound(Guid.NewGuid().ToString("N"));
            });
        }
    }

    [Test]
    public async Task MountedUniqueStudyRebindsAnalyzerToCommittedSeedData()
    {
        var analyzer = await SpawnTarget("PlantAnalyzer");
        EntityUid module = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            module = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(TargetCoords));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(analyzer),
                PlantSelectorModuleComponent.SlotId, module, null), Is.True);
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(module, "selectorUniqueResources", out var solution, out _), Is.True);
            Assert.That(solutions.TryAddReagent(solution!.Value, "DLAurelin", FixedPoint2.New(30)), Is.True);
            Assert.That(solutions.TryAddReagent(solution.Value, "DLFangsap", FixedPoint2.New(30)), Is.True);
        });
        await Pickup(analyzer, deleteHeld: false);
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(analyzer, seed, 36);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                out var scan), Is.True);
            Assert.That(scan!.CanOpenSelector, Is.True);
            CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
                new SelectorOpenMessage(scan.Target, scan.GeneRevision));
        });
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(analyzer), PlantSelectorUiKey.Key,
                out var state), Is.True);
            Assert.That(state!.Nodes.Any(node => node.Id == "unique-selfharvest"), Is.True);
            CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantSelectorUiKey.Key,
                new SelectorUniqueStudyMessage(state.SessionId, state.StateVersion, state.Revision, "unique-selfharvest"));
        });
        await RunTicks(12);
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(analyzer);
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            var snapshot = SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData;
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(snapshot!.Value).OwnedNodes,
                Does.Contain("unique-selfharvest"));
            Assert.That(SEntMan.GetComponent<PlantAnalyzerComponent>(uid).Plant, Is.EqualTo(snapshot));
            Assert.That(ui.IsUiOpen(uid, PlantAnalyzerUiKey.Key, SPlayer), Is.True);
            Assert.That(ui.IsUiOpen(uid, PlantSelectorUiKey.Key, SPlayer), Is.True);
            Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(module, "selectorUniqueResources",
                out _, out var stock), Is.True);
            Assert.That(stock!.Volume, Is.EqualTo(FixedPoint2.Zero));
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task SpeciesPurchaseUpdatesActualSpecimenAndKeepsSameUi(bool living, bool mounted)
    {
        var device = await SpawnTarget(mounted ? "PlantAnalyzer" : "PlantSelector");
        EntityUid paymentSource = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            paymentSource = ToServer(device);
            if (mounted)
            {
                paymentSource = SEntMan.SpawnEntity("PlantSelector", SEntMan.GetCoordinates(TargetCoords));
                Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(device),
                    PlantSelectorModuleComponent.SlotId, paymentSource, null), Is.True);
            }
        });
        var initial = FixedPoint2.FromCents(90025);
        await Deposit(device, initial);
        var specimen = await SpawnTarget(living ? "hydroponicsTray" : "AmbrosiaVulgarisSeeds");
        EntityUid oldPlant = EntityUid.Invalid;
        if (living)
        {
            await Server.WaitAssertion(() =>
            {
                oldPlant = SEntMan.SpawnEntity("AmbrosiaVulgarisPlants", SEntMan.GetCoordinates(TargetCoords));
                SEntMan.System<PlantTraySystem>().PlantingPlantInTray(ToServer(specimen),oldPlant);
                SEntMan.GetComponent<PlantHolderComponent>(oldPlant).NextUpdate = TimeSpan.MaxValue;
            });
            await RunTicks(6);
        }
        await Scan(device, specimen, mounted ? 36 : 10);
        if (mounted)
        {
            await Client.WaitAssertion(() =>
            {
                Assert.That(CUiSys.TryGetUiState<BotanyAnalyzerState>(ToClient(device),PlantAnalyzerUiKey.Key,out var scan),Is.True);
                CUiSys.ClientSendUiMessage(ToClient(device),PlantAnalyzerUiKey.Key,new SelectorOpenMessage(scan!.Target,scan.GeneRevision));
            });
            await RunTicks(10);
        }
        SelectorPlanMessage confirmation = default!;
        string session = string.Empty;
        BigInteger cost = 0;
        NetEntity oldTarget = default;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state),Is.True);
            var map = state!.ToMap();
            Assert.That(map.SpeciesId, Is.EqualTo("AmbrosiaVulgarisPlants"));
            session = state.SessionId; oldTarget = state.Target;
            var target = map.Nodes.Single(n=>n.TargetSpeciesId=="AmbrosiaDeusPlants").Id;
            var plan = map.Nodes.Where(n=>n.Id!="root"&&(n.TargetSpeciesId==null||n.Id==target)).Select(n=>n.Id).ToArray();
            var quote = GenomePurchase.QuotePath(map,new HashSet<string>(state.Owned),plan,target,900);
            Assert.That(quote.Accepted, Is.True);
            cost = quote.Cost;
            var steps = quote.Steps.Select(n=>n.NodeId).ToArray();
            var expected = cost.ToString(CultureInfo.InvariantCulture);
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,new SelectorPlanMessage(1,state.SessionId,state.Target,
                state.RoundSeed,state.SpeciesId,state.Revision,plan,target,steps,expected,false,state.StateVersion));
            confirmation = new SelectorPlanMessage(1,state.SessionId,state.Target,state.RoundSeed,state.SpeciesId,state.Revision,
                plan,target,steps,expected,true,state.StateVersion);
        });
        await RunTicks(6);
        await Client.WaitAssertion(()=>CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,confirmation));
        await RunTicks(12);
        await Server.WaitAssertion(() =>
        {
            var payment = SEntMan.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryReadStoredExact(paymentSource,out var stock),Is.True);
            Assert.That(stock,Is.EqualTo(initial.Value-cost*100));
            if (living)
            {
                var replacement = SEntMan.GetComponent<PlantTrayComponent>(ToServer(specimen)).PlantEntity!.Value;
                Assert.That(replacement,Is.Not.EqualTo(oldPlant));
                Assert.That(SEntMan.GetComponent<MetaDataComponent>(replacement).EntityPrototype!.ID,Is.EqualTo("AmbrosiaDeusPlants"));
                if (mounted)
                    Assert.That(SEntMan.GetComponent<PlantAnalyzerComponent>(ToServer(device)).Target,Is.EqualTo(replacement));
            }
            else
            {
                var seed = SEntMan.GetComponent<SeedComponent>(ToServer(specimen));
                Assert.That(seed.PlantProtoId.Id,Is.EqualTo("AmbrosiaDeusPlants"));
            }
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state),Is.True);
            Assert.That(state!.SessionId,Is.EqualTo(session));
            Assert.That(state.SpeciesId,Is.EqualTo("AmbrosiaDeusPlants"));
            Assert.That(state.Owned,Is.EquivalentTo(new[]{"root"}));
            Assert.That(state.Target == oldTarget,Is.EqualTo(!living));
            if (!living)
            {
                var sprite = CEntMan.GetComponent<SpriteComponent>(ToClient(specimen));
                Assert.That(sprite[0].ActualRsi?.Path.ToString(),Does.Contain("ambrosia_deus.rsi"));
            }
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,confirmation);
        });
        await RunTicks(6);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(paymentSource,out var stock),Is.True);
            Assert.That(stock,Is.EqualTo(initial.Value-cost*100));
        });

        SelectorPlanMessage nextConfirm=default!;
        BigInteger nextCost=0;
        string nextNode=string.Empty;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state), Is.True);
            Assert.That(state!.SessionId,Is.EqualTo(session));
            var map=state.ToMap();
            var edge=map.Edges.First(e=>e.From=="root"||e.To=="root");
            nextNode=edge.From=="root"?edge.To:edge.From;
            var plan=new[]{nextNode};
            var quote=GenomePurchase.QuotePlan(map,new HashSet<string>(state.Owned),plan,900-cost);
            Assert.That(quote.Accepted,Is.True);
            nextCost=quote.Cost;
            var expected=nextCost.ToString(CultureInfo.InvariantCulture);
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,new SelectorPlanMessage(2,state.SessionId,state.Target,
                state.RoundSeed,state.SpeciesId,state.Revision,plan,null,plan,expected,false,state.StateVersion));
            nextConfirm=new SelectorPlanMessage(2,state.SessionId,state.Target,state.RoundSeed,state.SpeciesId,state.Revision,
                plan,null,plan,expected,true,state.StateVersion);
        });
        await RunTicks(6);
        await Client.WaitAssertion(()=>CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,nextConfirm));
        await RunTicks(12);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state), Is.True);
            Assert.That(state!.SessionId,Is.EqualTo(session));
            Assert.That(state.Owned,Is.EquivalentTo(new[]{"root",nextNode}));
        });
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(paymentSource,out var stock),Is.True);
            Assert.That(stock,Is.EqualTo(initial.Value-(cost+nextCost)*100));
        });
    }


    [Test]
    public async Task ImmediateShortestPathRejectsInsufficientAndStaleThenRetriesWithoutDoubleSpend()
    {
        var device=await SpawnTarget("PlantSelector");
        var initial=FixedPoint2.FromCents(2025);
        await Deposit(device,initial);
        var seed=await SpawnTarget("AloeSeeds");
        await Scan(device,seed,10);
        SelectorPlanMessage Make(BotanySelectorState state,long id,string target,bool malformed=false)
        {
            var map=state.ToMap();
            var quote=GenomePurchase.QuotePathRequirements(map,new HashSet<string>(state.Owned),map.Nodes.Select(n=>n.Id),target);
            Assert.That(quote.Accepted,Is.True);
            var route=quote.Steps.Select(step=>step.NodeId).ToArray();
            var plan=malformed?route.Concat(new[]{"root"}).ToArray():route;
            return new SelectorPlanMessage(id,state.SessionId,state.Target,state.RoundSeed,state.SpeciesId,state.Revision,
                plan,target,route,quote.Cost.ToString(CultureInfo.InvariantCulture),false,state.StateVersion,executeImmediately:true);
        }
        SelectorPlanMessage first=default!;
        SelectorPlanMessage stale=default!;
        string one=string.Empty,two=string.Empty;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state),Is.True);
            var edge=state!.Edges.First(e=>e.From=="root"||e.To=="root");
            one=edge.From=="root"?edge.To:edge.From;
            first=Make(state,1,one); stale=Make(state,2,one);
            Assert.That(first.ExpectedCost,Is.EqualTo("10"));
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,first);
        });
        await RunTicks(12);
        async Task AssertProgress(int cents,string[] owned)
        {
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(ToServer(device),out var stock),Is.True);
                Assert.That(stock,Is.EqualTo(new BigInteger(cents)));
                var genetics=SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData!.Value;
                Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(genetics).OwnedNodes,Is.EquivalentTo(owned));
            });
        }
        await AssertProgress(1025,new[]{"root",one});
        await Client.WaitAssertion(() =>
        {
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,first); // duplicate immediate ID
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,stale); // stale revision/stock
        });
        await RunTicks(6);
        await AssertProgress(1025,new[]{"root",one});
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state),Is.True);
            var map=state!.ToMap();var owned=new HashSet<string>(state.Owned);
            var far=map.Nodes.Where(n=>n.Kind!=NodeKind.Transition&&!owned.Contains(n.Id)).Select(n=>
                (n.Id,Quote:GenomePurchase.QuotePathRequirements(map,owned,map.Nodes.Select(x=>x.Id),n.Id)))
                .First(x=>x.Quote.Accepted&&x.Quote.Cost>10).Id;
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,Make(state,3,far));
        });
        await RunTicks(6);
        await AssertProgress(1025,new[]{"root",one});
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state),Is.True);
            var map=state!.ToMap();var owned=new HashSet<string>(state.Owned);
            two=map.Nodes.Where(n=>!owned.Contains(n.Id)).First(n=>GenomePurchase.QuotePathRequirements(map,owned,
                map.Nodes.Select(x=>x.Id),n.Id) is {Accepted:true,Cost:var cost}&&cost==10).Id;
            // Deliberately give the server a surplus OrderedPlan that does not match the path.
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,Make(state,4,two,malformed:true));
        });
        await RunTicks(6);
        await AssertProgress(1025,new[]{"root",one});
        SelectorPlanMessage retry=default!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),PlantSelectorUiKey.Key,out var state),Is.True);
            retry=Make(state!,5,two);
            CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,retry);
        });
        await RunTicks(12);
        await AssertProgress(25,new[]{"root",one,two});
        await Client.WaitAssertion(()=>CUiSys.ClientSendUiMessage(ToClient(device),PlantSelectorUiKey.Key,retry));
        await RunTicks(6);
        await AssertProgress(25,new[]{"root",one,two});
    }

    [Test]
    public async Task ImmediateWholePlanChecksExactOrderedStepsAndPriceBeforeOneDebit()
    {
        var device = await SpawnTarget("PlantSelector");
        await Deposit(device, FixedPoint2.FromCents(2025));
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(device, seed, 10);
        SelectorPlanMessage Make(BotanySelectorState state, long id, string[] plan,
            string[] expected, string cost) => new(id, state.SessionId, state.Target, state.RoundSeed,
            state.SpeciesId, state.Revision, plan, null, expected, cost, false, state.StateVersion,
            executeImmediately: true);

        string[] wanted = [];
        SelectorPlanMessage retry = default!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),
                PlantSelectorUiKey.Key, out var state), Is.True);
            var roots = state!.Edges.Where(e => e.From == "root" || e.To == "root")
                .Select(e => e.From == "root" ? e.To : e.From).Distinct().Take(3).ToArray();
            Assert.That(roots.Length, Is.EqualTo(3));
            wanted = roots.Take(2).ToArray();
            // Sufficient actual stock, but wrong displayed price and wrong order: fail closed.
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key,
                Make(state, 1, wanted, wanted, "19"));
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key,
                Make(state, 2, wanted, wanted.Reverse().ToArray(), "20"));
            // Three whole nodes cost 30: no partial learning/debit on 20.25 physical units.
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key,
                Make(state, 3, roots, roots, "30"));
        });
        await RunTicks(8);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(ToServer(device),
                out var stock), Is.True);
            Assert.That(stock, Is.EqualTo(new BigInteger(2025)));
            var seedComp = SEntMan.GetComponent<SeedComponent>(ToServer(seed));
            // No editable snapshot was staged or charged by either invalid request.
            Assert.That(seedComp.PlantData, Is.Null);
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),
                PlantSelectorUiKey.Key, out var state), Is.True);
            retry = Make(state!, 4, wanted, wanted, "20");
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key, retry);
        });
        await RunTicks(12);
        async Task AssertProgress()
        {
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(ToServer(device),
                    out var stock), Is.True);
                Assert.That(stock, Is.EqualTo(new BigInteger(25)));
                var snapshot = SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData!.Value;
                Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(snapshot).OwnedNodes,
                    Is.EquivalentTo(wanted.Append("root")));
            });
        }
        await AssertProgress();
        await Client.WaitAssertion(() => CUiSys.ClientSendUiMessage(ToClient(device),
            PlantSelectorUiKey.Key, retry));
        await RunTicks(8);
        await AssertProgress();
    }

    // Real client BUI close is a separate predicted network event, not a local fake.
    // Legacy quote-only is intentionally noncommitting; both explicit study modes
    // must finish once their valid request precedes the close on the server.
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task PurchaseSentBeforeCloseCommitsOnceAndReopenShowsState(bool immediate, bool path)
    {
        var device = await SpawnTarget("PlantSelector");
        await Deposit(device);
        var seed = await SpawnTarget("AloeSeeds");
        await Scan(device, seed, 10);

        SelectorPlanMessage intent = default!;
        SelectorPlanMessage stale = default!;
        string learned = string.Empty;
        string originalSession = string.Empty;
        await Client.WaitAssertion(() =>
        {
            var owner = ToClient(device);
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(owner, PlantSelectorUiKey.Key,
                out var state), Is.True);
            Assert.That(CUiSys.TryGetOpenUi(owner, PlantSelectorUiKey.Key, out var bui), Is.True);
            Assert.That(bui!.IsOpened, Is.True);
            originalSession = state!.SessionId;
            var edge = state.Edges.First(e => e.From == "root" || e.To == "root");
            learned = edge.From == "root" ? edge.To : edge.From;
            string[] nodes = [learned];
            var target = path ? learned : null;
            intent = new(1, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                state.Revision, nodes, target, nodes, "10", false, state.StateVersion,
                executeImmediately: immediate);
            stale = immediate ? intent : new(1, state.SessionId, state.Target, state.RoundSeed,
                state.SpeciesId, state.Revision, nodes, null, nodes, "10", true, state.StateVersion);

            // No intervening tick, wait-for-reply, or simulated server mutation.
            bui.SendMessage(intent);
            bui.Close();
        });
        await RunTicks(30);

        var expectedCents = new BigInteger(immediate ? 2025 : 3025);
        var expectedOwned = immediate ? new[] { "root", learned } : new[] { "root" };

        async Task AssertProgress(bool closed)
        {
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.System<SharedUserInterfaceSystem>().IsUiOpen(ToServer(device), PlantSelectorUiKey.Key, SPlayer),
                    Is.EqualTo(!closed));
                Assert.That(SEntMan.System<PlantSelectorPaymentSystem>().TryReadStoredExact(ToServer(device),
                    out var stock), Is.True);
                Assert.That(stock, Is.EqualTo(expectedCents));
                var snapshot = SEntMan.GetComponent<SeedComponent>(ToServer(seed)).PlantData;
                if (!immediate)
                    Assert.That(snapshot, Is.Null, "Legacy quote is not a debit without confirmation.");
                else
                    Assert.That(SEntMan.GetComponent<PlantSelectorStateComponent>(snapshot!.Value).OwnedNodes,
                        Is.EquivalentTo(expectedOwned));
            });
        }
        await AssertProgress(closed: true);
        // Wait for the authoritative close to reach the client and the old BUI to dispose.
        await Pair.RunUntilSynced();
        await Pair.ReallyBeIdle(5);
        await Client.WaitAssertion(() =>
            Assert.That(CUiSys.TryGetOpenUi(ToClient(device), PlantSelectorUiKey.Key, out _), Is.False));

        // A genuine new scan: prior committed state must survive disposing the old UI.
        await Scan(device, seed, 10);
        await Pair.RunUntilSynced();
        await Pair.ReallyBeIdle(5);
        await AssertProgress(closed: false);
        await Client.WaitAssertion(() =>
        {
            var owner = ToClient(device);
            Assert.That(CUiSys.TryGetOpenUi(owner, PlantSelectorUiKey.Key, out var reopened), Is.True);
            Assert.That(reopened!.IsOpened, Is.True);
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(owner, PlantSelectorUiKey.Key,
                out var state), Is.True);
            Assert.That(state!.SessionId, Is.Not.EqualTo(originalSession));
            Assert.That(state.Owned, Is.EquivalentTo(expectedOwned));
            Assert.That(state.StoredMutagenCents, Is.EqualTo(expectedCents.ToString(CultureInfo.InvariantCulture)));
            // Malicious late/replayed request carries the exact OLD session credentials.
            // Send it via a newly open legitimate UI so actual server gating is exercised.
            CUiSys.ClientSendUiMessage(owner, PlantSelectorUiKey.Key, stale);
        });
        await RunTicks(10);
        await AssertProgress(closed: false);

        // A valid request for this new session is still forbidden if physical access
        // has already been lost by the time the server handles it.
        SelectorPlanMessage forbidden = default!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<BotanySelectorState>(ToClient(device),
                PlantSelectorUiKey.Key, out var state), Is.True);
            var unlearned = state!.Edges.Where(e => e.From == "root" || e.To == "root")
                .Select(e => e.From == "root" ? e.To : e.From).First(id => !state.Owned.Contains(id));
            string[] nodes = [unlearned];
            forbidden = new(2, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                state.Revision, nodes, null, nodes, "10", false, state.StateVersion, executeImmediately: true);
        });
        await Server.WaitAssertion(() =>
            Assert.That(HandSys.TryDrop(SPlayer, handsComp: Hands), Is.True));
        // No network tick between the authoritative drop and outdated client's request.
        await Client.WaitAssertion(() =>
            CUiSys.ClientSendUiMessage(ToClient(device), PlantSelectorUiKey.Key, forbidden));
        await RunTicks(40);
        await AssertProgress(closed: true);
    }

}
