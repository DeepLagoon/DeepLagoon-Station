#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._DeepLagoon.WebUI;
using Content.Client.Shuttles.UI;
using Content.Shared._DeepLagoon.WebUI;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.ShipGuns;
using Content.Shared.Shuttles.BUIStates;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ShuttleWeaponInputTests
{
    [Test]
    public async Task PredictedReopeningRestoresSavedWeaponKeysWithoutAssigningThemAgain()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server.EntMan;
        var client = pair.Client.EntMan;
        EntityUid console = default;
        NetEntity[] guns = [];
        await pair.Client.WaitPost(() =>
        {
            pair.Client.CfgMan.SetCVar(WebUiCVars.InterfaceStyle, 1);
            pair.Client.CfgMan.SetCVar(WebUiCVars.WindowStyles, "");
        });
        await pair.Server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var x = 0; x < 3; x++)
                for (var y = 0; y < 2; y++)
                    maps.SetTile(map.Grid, new Robust.Shared.Maths.Vector2i(x, y), map.Tile.Tile);
            var actor = server.SpawnEntity("MobHuman", map.GridCoords);
            var session = pair.Server.PlayerMan.Sessions.Single();
            pair.Server.PlayerMan.SetAttachedEntity(session, actor);
            server.EnsureComponent<Content.Server.Shuttles.Components.ShuttleComponent>(map.Grid.Owner);
            console = server.SpawnEntity("ComputerShuttle", map.GridCoords.Offset(new Vector2(.5f)));
            server.RemoveComponent<Content.Server.Power.Components.ApcPowerReceiverComponent>(console);
            var control = server.SpawnEntity(null, map.GridCoords.Offset(new Vector2(1.5f, .5f)));
            server.System<SharedTransformSystem>().AnchorEntity(control);
            server.AddComponent<Content.Server._Mono.FireControl.FireControlServerComponent>(control).ProcessingPower = 100;
            var saved = server.EnsureComponent<Content.Server._DeepLagoon.Shuttles.ShuttleWeaponBindingsComponent>(map.Grid.Owner);
            var bindings = new Dictionary<Guid, string>();
            saved.Players[session.UserId.UserId] = bindings;
            guns = Enumerable.Range(0, 2).Select(index =>
            {
                var gun = server.SpawnEntity(null, map.GridCoords.Offset(new Vector2(index + .5f, 1.5f)));
                server.System<SharedTransformSystem>().AnchorEntity(gun);
                server.System<MetaDataSystem>().SetEntityName(gun, "Gun " + index);
                server.AddComponent<Content.Server._Mono.FireControl.FireControllableComponent>(gun);
                server.AddComponent<ShipGunTypeComponent>(gun).Type = ShipGunType.Ballistic;
                var identity = Guid.NewGuid();
                server.AddComponent<Content.Server._DeepLagoon.Shuttles.ShuttleWeaponIdentityComponent>(gun).Identity = identity;
                bindings[identity] = "Num7";
                return server.GetNetEntity(gun);
            }).ToArray();
            server.System<SharedUserInterfaceSystem>().OpenUi(console, Content.Shared.Shuttles.Components.ShuttleConsoleUiKey.Key, actor);
        });
        var netConsole = server.GetNetEntity(console);
        await pair.RunTicksSync(30);
        for (var opening = 0; opening < 3; opening++)
        {
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(client.System<Robust.Client.GameObjects.UserInterfaceSystem>().TryGetOpenUi(
                    client.GetEntity(netConsole), Content.Shared.Shuttles.Components.ShuttleConsoleUiKey.Key, out var bui), Is.True);
                var window = (ShuttleConsoleWindow) typeof(Content.Client.Shuttles.BUI.ShuttleConsoleBoundUserInterface)
                    .GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bui)!;
                Assert.That(window.CombatPanel.WeaponsList.Keys, Is.EquivalentTo(guns));
                Assert.That(guns.Select(window.CombatPanel.WeaponKey), Is.All.EqualTo("Num7"),
                    $"Opening {opening}: saved bindings must arrive without opening the assignment dialog.");
                using var state = System.Text.Json.JsonDocument.Parse(window.CombatPanel.TguiState().ToString());
                Assert.That(state.RootElement.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("keyLabel").GetString()),
                    Is.All.EqualTo("7"), "The browser must receive the key labels immediately after reopening.");
                bui!.Close();
            });
            await pair.RunTicksSync(20);
            if (opening == 2) break;
            await pair.Client.WaitPost(() => client.System<Robust.Client.GameObjects.UserInterfaceSystem>().OpenUi(
                client.GetEntity(netConsole), Content.Shared.Shuttles.Components.ShuttleConsoleUiKey.Key, predicted: true));
            await pair.RunTicksSync(30);
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RawKeysAndMouseChordsSelectWeaponsAndCaptureBindingsWithDecorativeOverlays()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            pair.Client.ResolveDependency<IConfigurationManager>().SetCVar(WebUiCVars.InterfaceStyle, 1);
            var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
            var input = pair.Client.ResolveDependency<IInputManager>();
            // The headless integration client does not load the player's keybind file.
            input.RegisterBinding(new KeyBindingRegistration
            {
                Function = Content.Shared.Input.ContentKeyFunctions.ShuttleStrafeUp,
                BaseKey = Keyboard.Key.W,
            }, markModified: false);
            ui.ClearWindows();
            ui.KeyboardFocused?.ReleaseKeyboardFocus();
            using var window = new ShuttleConsoleWindow();
            window.OpenCentered();
            // WindowRoot also has non-window overlays in the real client. They must
            // not disable the console's raw input or the assignment dialog.
            using var decoration = new Control { MouseFilter = Control.MouseFilterMode.Ignore };
            ui.WindowRoot.AddChild(decoration);
            var entities = pair.Client.EntMan;
            var ids = new List<EntityUid>();
            foreach (var type in new[] { ShipGunType.Ballistic, ShipGunType.Ballistic, ShipGunType.Energy })
            {
                var uid = entities.SpawnEntity(null, MapCoordinates.Nullspace);
                entities.AddComponent<ShipGunTypeComponent>(uid).Type = type;
                ids.Add(uid);
            }
            var net = ids.Select(uid => entities.GetNetEntity(uid)).ToArray();
            var nav = new NavInterfaceState(512, null, null, new(), Content.Shared._NF.Shuttles.Events.InertiaDampeningMode.Dampen);
            window.CombatPanel.UpdateStatus(new FireControlConsoleBoundInterfaceState(true,
                net.Select((id, index) => new FireControllableEntry(id, default, "Gun " + index)).ToArray(), nav));
            window.SetWeaponBindings(new() { [net[0]] = "Num7", [net[1]] = "Num7" });
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var route = typeof(ShuttleConsoleWindow).GetMethod("WeaponPointerAt", flags)!;
            typeof(ShuttleConsoleWindow).GetMethod("UpdateWeaponCardBounds", flags)!
                .Invoke(window, [$"{net[0]},0.1,0.1,0.1,0.1"]);
            void Mouse(Keyboard.Key key, bool shift = false, bool control = false)
            {
                var args = new KeyEventArgs(key, false, false, control, shift, false, 0);
                Assert.That(route.Invoke(window, [args, new Vector2(.15f, .15f)]), Is.EqualTo(true));
                Assert.That(args.Handled, Is.True, "Native card input must not also reach CEF and toggle twice.");
            }
            void Selected(params bool[] expected) => Assert.That(net.Select(id => window.CombatPanel.WeaponsList[id].Pressed), Is.EqualTo(expected));
            KeyEventArgs Key(Keyboard.Key key, bool repeat = false, bool shift = false)
            {
                var args = new KeyEventArgs(key, repeat, false, false, shift, false, 0);
                input.KeyDown(args);
                input.KeyUp(new KeyEventArgs(key, false, false, false, shift, false, 0));
                return args;
            }

            Mouse(Keyboard.Key.MouseLeft, shift: true); Selected(true, true, false);
            Mouse(Keyboard.Key.MouseLeft, shift: true); Selected(false, false, false);
            Mouse(Keyboard.Key.MouseLeft, shift: true, control: true); Selected(true, true, true);
            Mouse(Keyboard.Key.MouseLeft, shift: true, control: true); Selected(false, false, false);
            Assert.That(Key(Keyboard.Key.Num7).Handled, Is.True); Selected(true, true, false);
            Key(Keyboard.Key.Num7, repeat: true); Selected(true, true, false);
            Key(Keyboard.Key.Num7, shift: true); Selected(true, true, false);
            Key(Keyboard.Key.Num7); Selected(false, false, false);

            using (var text = new LineEdit())
            {
                ui.WindowRoot.AddChild(text);
                text.GrabKeyboardFocus();
                Key(Keyboard.Key.Num7); Selected(false, false, false);
                text.ReleaseKeyboardFocus();
            }
            using (var other = new DefaultWindow())
            {
                other.OpenCentered();
                Key(Keyboard.Key.Num7); Selected(false, false, false);
                other.Close();
            }

            Mouse(Keyboard.Key.MouseMiddle);
            var popup = (DefaultWindow) typeof(ShuttleConsoleWindow).GetField("_bindingWindow", flags)!.GetValue(window)!;
            Assert.That(popup.IsOpen, Is.True);
            decoration.SetPositionInParent(ui.WindowRoot.ChildCount - 1);
            Assert.That(Key(Keyboard.Key.Num8).Handled, Is.True);
            Assert.That(typeof(ShuttleConsoleWindow).GetField("_pendingWeaponKey", flags)!.GetValue(window), Is.EqualTo("Num8"));
            Key(Keyboard.Key.W);
            Assert.That(typeof(ShuttleConsoleWindow).GetField("_pendingWeaponKey", flags)!.GetValue(window), Is.Null,
                "A flight binding must remain unavailable for weapons.");
            Assert.That(((Button) typeof(ShuttleConsoleWindow).GetField("_bindingSave", flags)!.GetValue(window)!).Disabled, Is.True);
            Key(Keyboard.Key.Escape);
            Assert.That(popup.IsOpen, Is.False);
            Key(Keyboard.Key.Num7); Selected(true, true, false);

            // Removing guns or leaving the pilot page must disable stale bindings.
            window.CombatPanel.ClearWeapons();
            Assert.That(Key(Keyboard.Key.Num7).Handled, Is.False);
            window.Close();
            foreach (var uid in ids) entities.DeleteEntity(uid);
        });
        await pair.CleanReturnAsync();
    }
}
