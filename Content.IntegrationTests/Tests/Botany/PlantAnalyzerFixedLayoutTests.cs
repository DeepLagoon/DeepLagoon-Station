using System.Linq;
using System.Numerics;
using Content.Client.Atmos.UI;
using Content.Client.Botany.UI;
using Content.Shared.Atmos;
using Content.Shared.Botany;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantAnalyzerFixedLayoutTests
{
    [TestCase(1.25f, 960, false)]
    [TestCase(1.25f, 960, true)]
    [TestCase(1.5f, 750, false)]
    [TestCase(1.5f, 750, true)]
    public async Task GeneDrawerStaysReachableWithoutCoveringAnalyzer(float scale, int width, bool rightEdge)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        PlantAnalyzerWindow window = default!;
        AnalyzerGeneDrawer drawer = default!;
        await client.WaitAssertion(() =>
        {
            ui.RootControl.DisableAutoScaling = true;
            client.ResolveDependency<Robust.Shared.Configuration.IConfigurationManager>()
                .SetCVar(Robust.Shared.CVars.DisplayUIScale, MathF.Max(scale, ui.WindowRoot.PixelWidth / (float) width));
        });
        await pair.RunTicksSync(5);
        var initial = Vector2.Zero;
        await client.WaitAssertion(() =>
        {
            var parent = ui.WindowRoot;
            window = new PlantAnalyzerWindow();
            var free = parent.Width - window.SetWidth;
            // A full-width window has the same left/right origin. Move it a
            // little beyond the chosen edge to exercise both actual sides.
            var edgeOffset = free < 1f ? 25f : 0f;
            initial = new Vector2(rightEdge ? free + edgeOffset : -edgeOffset, 0f);
            window.Open(initial);
            drawer = parent.Children.OfType<AnalyzerGeneDrawer>().Single();
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(ui.WindowRoot.Width - window.Width, Is.LessThan(318f),
                "A full-width drawer cannot fit alongside the analyzer without moving it.");
            AssertTabReachable();
            Assert.That(window.Position, Is.EqualTo(initial));
        });
        await Toggle();
        await client.WaitAssertion(AssertRevealed);

        // A regular drag is allowed beyond both viewport edges (including the
        // bottom edge). The bank stays attached without sharing the analyzer.
        var offset = Vector2.Zero;
        var moved = Vector2.Zero;
        await client.WaitAssertion(() =>
        {
            offset = drawer.Position - window.Position;
            moved = new Vector2(-45, ui.WindowRoot.Height - 40f);
            LayoutContainer.SetPosition(window, moved);
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(window.Position, Is.EqualTo(moved));
            Assert.That(drawer.Position.X, Is.EqualTo(moved.X + offset.X).Within(0.1f));
            Assert.That(drawer.Position.Y, Is.EqualTo(moved.Y + offset.Y).Within(0.1f));
            AssertAdjacent();
        });

        // Simulate dragging so only the arrow at the far end of the expanded
        // pane is still on-screen. Clicking it must not strand the collapsed
        // arrow off-screen with its analyzer, and reopening must not overlap.
        await client.WaitAssertion(() =>
        {
            var dockRight = drawer.Position.X > window.Position.X;
            var drawerX = dockRight ? 28f - drawer.Width : ui.WindowRoot.Width - 28f;
            moved = new Vector2(drawerX - offset.X, 0f);
            LayoutContainer.SetPosition(window, moved);
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(window.Position, Is.EqualTo(moved), "No continuous screen clamp during drag.");
            AssertAdjacent();
            AssertTabReachable();
        });
        await Toggle();
        await client.WaitAssertion(() =>
        {
            Assert.That(drawer.Expanded, Is.False);
            AssertTabReachable();
        });
        await Toggle();
        await client.WaitAssertion(AssertRevealed);
        Vector2 settled = default;
        await client.WaitAssertion(() => settled = window.Position);
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(window.Position, Is.EqualTo(settled), "Revealing must not keep moving the window every frame.");
            AssertRevealed();
            window.Close();
            Assert.That(drawer.Parent, Is.Null);
        });
        await pair.CleanReturnAsync();

        void AssertTabReachable()
        {
            var toggle = drawer.FindControl<Button>("Toggle");
            var tabX = toggle.GlobalPosition.X - ui.WindowRoot.GlobalPosition.X;
            Assert.That(tabX, Is.GreaterThanOrEqualTo(-0.1f), "Collapsed/expanded arrow must remain reachable.");
            Assert.That(tabX + toggle.Width, Is.LessThanOrEqualTo(ui.WindowRoot.Width + 0.1f));
        }

        void AssertAdjacent()
        {
            Assert.That(MathF.Min(MathF.Abs(drawer.Position.X + drawer.Width - window.Position.X),
                MathF.Abs(window.Position.X + window.Width - drawer.Position.X)), Is.LessThan(0.1f),
                "The full drawer must meet an outside edge of the analyzer, never cover it.");
            Assert.That(drawer.Height, Is.EqualTo(window.Height).Within(0.1f));
        }

        void AssertRevealed()
        {
            Assert.That(drawer.Expanded, Is.True);
            Assert.That(drawer.Position.X, Is.GreaterThanOrEqualTo(-0.1f));
            Assert.That(drawer.Position.X + drawer.Width, Is.LessThanOrEqualTo(ui.WindowRoot.Width + 0.1f));
            Assert.That(drawer.GetPositionInParent(), Is.GreaterThan(window.GetPositionInParent()));
            AssertAdjacent();
            AssertTabReachable();
        }

        async Task Toggle()
        {
            Button toggle = default!;
            Robust.Shared.Map.ScreenCoordinates cursor = default;
            await client.WaitAssertion(() =>
            {
                toggle = drawer.FindControl<Button>("Toggle");
                cursor = new Robust.Shared.Map.ScreenCoordinates(toggle.GlobalPixelPosition + toggle.PixelSize / 2f,
                    toggle.Window?.Id ?? default);
            });
            foreach (var key in new[] { Robust.Shared.Input.BoundKeyState.Down, Robust.Shared.Input.BoundKeyState.Up })
                await client.DoGuiEvent(toggle, new GUIBoundKeyEventArgs(Robust.Shared.Input.EngineKeyFunctions.UIClick,
                    key, cursor, default, Vector2.Zero, Vector2.Zero));
            await pair.RunTicksSync(5);
        }
    }

    [TestCase(1f, -45f)]
    [TestCase(1.5f, 45f)]
    public async Task AnalyzerRejectsManualSizeChangesButStillMoves(float scale, float resizeDelta)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        PlantAnalyzerWindow window = default!;
        await client.WaitAssertion(() =>
        {
            ui.RootControl.DisableAutoScaling = true;
            client.ResolveDependency<Robust.Shared.Configuration.IConfigurationManager>()
                .SetCVar(Robust.Shared.CVars.DisplayUIScale, scale);
        });
        await pair.RunTicksSync(5);
        var originalSize = Vector2.Zero;
        var originalPosition = Vector2.Zero;
        await client.WaitAssertion(() =>
        {
            window = new PlantAnalyzerWindow();
            window.OpenCentered();
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            originalSize = window.SetSize;
            Assert.That(Vector2.Distance(originalSize,
                Vector2.Min(new Vector2(796, 610), ui.WindowRoot.Size)), Is.LessThan(0.1f));
        });

        // Use the ordinary window's native drag handlers at the bottom-right
        // resize border, once for shrinking and once for enlarging.
        await Drag(new Vector2(window.Width - 2f, window.Height - 2f),
            new Vector2(resizeDelta, resizeDelta));
        await client.WaitAssertion(() =>
        {
            Assert.That(Vector2.Distance(window.SetSize, originalSize), Is.LessThan(0.1f),
                "A manual edge drag must never change the analyzer size.");
            Assert.That(window.Resizable, Is.False);
            originalPosition = window.Position;
        });

        // Title drag is still enabled and moves the actual native window.
        await Drag(new Vector2(window.Width / 2f, 14f), new Vector2(-60f, -30f));
        await client.WaitAssertion(() =>
        {
            Assert.That(Vector2.Distance(window.Position, originalPosition), Is.GreaterThan(1f),
                "Locking resize must not lock window position.");
            Assert.That(Vector2.Distance(window.SetSize, originalSize), Is.LessThan(0.1f));
            originalPosition = window.Position;
            window.Update(new BotanyAnalyzerState { Name = "seeds-wheat-name" });
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(Vector2.Distance(window.Position, originalPosition), Is.LessThan(0.1f));
            Assert.That(Vector2.Distance(window.SetSize, originalSize), Is.LessThan(0.1f));
            client.ResolveDependency<Robust.Shared.Configuration.IConfigurationManager>()
                .SetCVar(Robust.Shared.CVars.DisplayUIScale, scale == 1f ? 1.5f : 1f);
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(window.Resizable, Is.False);
            Assert.That(Vector2.Distance(window.SetSize,
                Vector2.Min(new Vector2(796, 610), ui.WindowRoot.Size)), Is.LessThan(0.1f),
                "Viewport fitting still works when UI scale changes.");
            window.Close();
        });
        await pair.CleanReturnAsync();

        async Task Drag(Vector2 relative, Vector2 delta)
        {
            Robust.Shared.Map.ScreenCoordinates start = default;
            Robust.Shared.Map.ScreenCoordinates end = default;
            Vector2 startPixels = default;
            Vector2 globalPosition = default;
            await client.WaitAssertion(() =>
            {
                startPixels = relative * window.UIScale;
                start = new Robust.Shared.Map.ScreenCoordinates(window.GlobalPixelPosition + startPixels, window.Window?.Id ?? default);
                end = new Robust.Shared.Map.ScreenCoordinates(start.Position + delta * window.UIScale, start.Window);
                globalPosition = end.Position / window.UIScale;
            });
            await client.DoGuiEvent(window, new GUIBoundKeyEventArgs(Robust.Shared.Input.EngineKeyFunctions.UIClick,
                Robust.Shared.Input.BoundKeyState.Down, start, false, relative, startPixels));
            await client.WaitPost(() =>
                typeof(Robust.Client.UserInterface.CustomControls.BaseWindow)
                    .GetMethod("MouseMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(window, new object[]
                    {
                        new GUIMouseMoveEventArgs(delta, window, globalPosition, end,
                            relative + delta, startPixels + delta * window.UIScale)
                    }));
            await client.DoGuiEvent(window, new GUIBoundKeyEventArgs(Robust.Shared.Input.EngineKeyFunctions.UIClick,
                Robust.Shared.Input.BoundKeyState.Up, end, false, relative + delta,
                startPixels + delta * window.UIScale));
            await pair.RunTicksSync(5);
        }
    }

    [Test]
    public async Task ReadingsAndBankStayInPlaceAcrossSpecimenChanges()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            using var window = new PlantAnalyzerWindow();
            window.OpenCentered();
            var root = pair.Client.ResolveDependency<IUserInterfaceManager>().WindowRoot;
            var drawer = root.Children.OfType<AnalyzerGeneDrawer>().Single();
            var pane = drawer.FindControl<PanelContainer>("Pane");
            pane.Visible = true;
            var reagents = pair.Client.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<ReagentPrototype>()
                .Take(64).ToDictionary(x => x.ID, _ => (FixedPoint2) 1);
            var rich = new BotanyAnalyzerState
            {
                Name = "seeds-extradimensionalorange-name",
                Traits = new AnalyzerTraits(100, 5, 80, 15, 3, 1),
                Growth = new AnalyzerGrowth(100, 15, 3, 3, 13, true, false, 25, 1, 3),
                CanOpenSelector = true,
                Chemicals = reagents,
                Consumed = new() { [Gas.Oxygen] = 2, [Gas.Nitrogen] = 2, [Gas.Plasma] = 2 },
                Exuded = new() { [Gas.Oxygen] = 2, [Gas.Nitrogen] = 2, [Gas.Plasma] = 2 },
                Candidates = Enumerable.Repeat("seeds-aloe-name", 64).ToList(),
                Warnings = Enumerable.Repeat(new AnalyzerWarning("botany-analyzer-low-water"), 64).ToList(),
                Bank = Enumerable.Range(1, 64).Select(x => new AnalyzerGeneSample(PlantGene.Endurance, x, 1)).ToArray(),
            };
            var empty = new BotanyAnalyzerState { Name = "seeds-wheat-name" };
            var viewports = new[]
            {
                window.FindControl<ScrollContainer>("WarningScroll"),
                window.FindControl<ScrollContainer>("ChemicalScroll"),
                window.FindControl<ScrollContainer>("MutationScroll"),
                (ScrollContainer) window.FindControl<GasDisplayControl>("Consumed").Parent!,
                (ScrollContainer) window.FindControl<GasDisplayControl>("Exuded").Parent!,
            };
            var bank = drawer.FindControl<BoxContainer>("BankList");
            var bankViewport = bank.Parent is ScrollContainer oldViewport
                ? oldViewport : (ScrollContainer) bank.Parent!.Parent!;
            foreach (var size in new[] { new Vector2(796, 610), new Vector2(750, 513) })
            {
                void Layout(BotanyAnalyzerState state)
                {
                    window.Update(state);
                    window.SetSize = size;
                    window.InvalidateMeasure();
                    window.Measure(size);
                    window.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
                    var drawerSize = new Vector2(drawer.DrawerWidth, window.Height);
                    drawer.SetSize = drawerSize;
                    drawer.InvalidateMeasure();
                    drawer.Measure(drawerSize);
                    drawer.Arrange(UIBox2.FromDimensions(Vector2.Zero, drawerSize));
                    foreach (var viewport in viewports.Append(bankViewport))
                    {
                        viewport.InvalidateArrange();
                        viewport.Arrange(UIBox2.FromDimensions(viewport.Position, viewport.Size));
                    }
                }

                UIBox2[] Geometry() => viewports.Append(bankViewport)
                    .Select(x => UIBox2.FromDimensions(x.GlobalPosition, x.Size)).ToArray();

                Layout(empty);
                var geometry = Geometry();
                Layout(rich);
                Assert.That(Geometry(), Is.EqualTo(geometry), "List lengths and specimen state must not change panel geometry.");
                foreach (var viewport in new[] { viewports[0], viewports[1], viewports[2], bankViewport })
                {
                    viewport.VScroll = 10000;
                    viewport.Arrange(UIBox2.FromDimensions(viewport.Position, viewport.Size));
                    Assert.That(viewport.GetScrollValue().Y, Is.Positive, "Overflow must remain reachable.");
                }

                Layout(empty);
                Assert.That(Geometry(), Is.EqualTo(geometry));
                Assert.That(viewports[0].VScroll, Is.Zero);
                Assert.That(viewports[1].GetScrollValue().Y, Is.Zero);
                Assert.That(viewports[2].VScroll, Is.Zero);
            }
            window.Close();
        });
        await pair.CleanReturnAsync();
    }
}