using System.Numerics;
using Content.Client._DeepLagoon.DigitalCamera;
using NUnit.Framework;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting;

namespace Content.Tests.Client;

[TestFixture]
public sealed class CameraChatLayerTest : RobustUnitTest
{
    public override UnitTestProject Project => UnitTestProject.Client;

    [OneTimeSetUp]
    public void InitializeUi() => IoCManager.Resolve<IUserInterfaceManager>().InitializeTesting();

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void ChatReceivesMouseAndRetainsKeyboardFocusOverFinder(bool floating, bool chatFirst)
    {
        var ui = IoCManager.Resolve<IUserInterfaceManager>();
        var root = ui.RootControl;
        var host = floating ? ui.WindowRoot : ui.StateRoot;
        var input = new Control
        {
            SetSize = new Vector2(150, 60),
            CanKeyboardFocus = true,
            MouseFilter = Control.MouseFilterMode.Stop
        };
        var finder = new Control { MouseFilter = Control.MouseFilterMode.Stop };
        LayoutContainer.SetAnchorPreset(finder, LayoutContainer.LayoutPreset.Wide);
        var screenSize = new Vector2(800, 600);
        var overInput = new ScreenCoordinates(new Vector2(20, 20) * root.UIScale, root.Window.Id);
        var outsideInput = new ScreenCoordinates(new Vector2(300, 300) * root.UIScale, root.Window.Id);

        try
        {
            if (!chatFirst)
                CameraCaptureSystem.PlaceFinder(finder, ui.PopupRoot, null);

            host.AddChild(input);
            input.GrabKeyboardFocus();
            if (floating)
                CameraCaptureSystem.PlaceFinder(finder, host, input);
            else
                CameraCaptureSystem.PlaceFinder(finder, root, ui.StateRoot);

            // This headless test has no UI frame loop to drain the layout
            // queue. Recompute the root even when the screen size is unchanged.
            root.InvalidateMeasure();
            root.Measure(screenSize);
            root.Arrange(UIBox2.FromDimensions(Vector2.Zero, screenSize));

            Assert.Multiple(() =>
            {
                Assert.That(ui.MouseGetControl(overInput), Is.SameAs(input));
                Assert.That(ui.MouseGetControl(outsideInput), Is.SameAs(finder));
                Assert.That(ui.KeyboardFocused, Is.SameAs(input));
            });

            input.Orphan();
            CameraCaptureSystem.PlaceFinder(finder, ui.PopupRoot, null);
            root.InvalidateMeasure();
            root.Measure(screenSize);
            root.Arrange(UIBox2.FromDimensions(Vector2.Zero, screenSize));

            Assert.Multiple(() =>
            {
                Assert.That(ui.MouseGetControl(overInput), Is.SameAs(finder));
                Assert.That(ui.KeyboardFocused, Is.Null);
            });
        }
        finally
        {
            input.Orphan();
            finder.Orphan();
        }
    }
}
