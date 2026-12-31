using System.Collections;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client.Administration.Managers;
using Content.Client.Ghost;
using Content.Client.Shuttles.UI;
using Content.Server.Administration.Managers;
using Content.Shared.CCVar;
using Content.Shared.Follower;
using Content.Shared.Follower.Components;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Moq;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class GhostCoordinateVisibilityTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Test]
    public async Task CoordinatesFollowViewerAndActiveRightsWithTheRadarOpen()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var server = pair.Server;
        var client = pair.Client;
        var admins = server.ResolveDependency<IAdminManager>();
        var session = server.PlayerMan.Sessions.Single();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        EntityUid ghost = default;
        EntityUid body = default;
        NetEntity contact = default;
        await server.WaitAssertion(() =>
        {
            cfg.SetCVar(CCVars.DebugCoordinatesAdminOnly, false);
            var entities = server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var map = maps.CreateMap(out var mapId);
            var grid = maps.CreateGridEntity(mapId);
            maps.SetTile(grid, Vector2i.Zero, new Tile(1));
            entities.EnsureComponent<IFFComponent>(grid);
            contact = entities.GetNetEntity(grid);
            ghost = entities.SpawnAttachedTo("MobObserver", new EntityCoordinates(map, Vector2.Zero));
            body = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(map, Vector2.One));
            server.PlayerMan.SetAttachedEntity(session, ghost);
            Assert.That(entities.System<SharedUserInterfaceSystem>()
                .TryGetUiState<NavBoundUserInterfaceState>(ghost, RadarConsoleUiKey.Key, out var state), Is.True);
            Assert.That(state!.State.HideCoords, Is.True);
            admins.PromoteHost(session);
        });
        await pair.RunTicksSync(30);

        RadarConsoleWindow window = null!;
        ShuttleNavControl radar = null!;
        IFFComponent iff = null!;
        IDebugMonitors monitors = null!;
        await client.WaitAssertion(() =>
        {
            iff = client.EntMan.GetComponent<IFFComponent>(client.EntMan.GetEntity(contact));
            Assert.That(iff.Address, Is.Not.Empty);
            window = new RadarConsoleWindow();
            window.OpenCentered();
            window.ConsoleHost!.Tgui.SwitchToNative();
            radar = window.FindControl<ShuttleNavControl>("RadarScreen");
            window.UpdateState(new NavInterfaceState(256, null, null, new(), default) { HideCoords = true });
            monitors = client.ResolveDependency<IUserInterfaceManager>().DebugMonitors;
            monitors.Visible = true;
            monitors.SetMonitor(DebugMonitor.Fps, true);
        });

        async Task Check(bool observing, bool active, bool adminOnly = false)
        {
            await pair.RunTicksSync(10);
            await client.WaitAssertion(() =>
            {
                Assert.That(client.EntMan.System<GhostSystem>().IsGhost, Is.EqualTo(observing));
                Assert.That(client.ResolveDependency<IClientAdminManager>().IsActive(), Is.EqualTo(active));
                Assert.That(client.ResolveDependency<IConfigurationManager>().GetCVar(CCVars.DebugCoordinatesAdminOnly),
                    Is.EqualTo(adminOnly));
                // The headless client ticks game systems without rendering a frame.
                var manager = typeof(ShuttleNavControl).Assembly.GetType("Content.Client.DebugMon.DebugMonitorManager", true)!;
                manager.GetMethod("FrameUpdate")!.Invoke(IoCManager.ResolveType(manager), null);
                var panels = ((Control) monitors).Children;
                Assert.That(panels.Single(p => p.GetType().Name == "DebugCoordsPanel").Visible,
                    Is.EqualTo(active || (!observing && !adminOnly)), "F3 coordinates");
                Assert.That(panels.Single(p => p.GetType().Name == "FpsCounter").Visible, Is.True);
                Assert.That(monitors.Visible, Is.True);
                CheckSignature(radar, iff, active || !observing);
            });
        }

        await Check(observing: true, active: true);
        await server.WaitPost(() => admins.DeAdmin(session));
        await Check(observing: true, active: false);
        await server.WaitAssertion(() =>
        {
            server.EntMan.System<FollowerSystem>().StartFollowingEntity(ghost, body);
            Assert.That(server.EntMan.GetComponent<FollowerComponent>(ghost).Following, Is.EqualTo(body));
        });
        await client.WaitPost(() =>
        {
            // Even another radar without the observer flag and a manual F3 toggle must respect the viewer.
            window.UpdateState(new NavInterfaceState(256, null, null, new(), default));
            monitors.SetMonitor(DebugMonitor.Coords, true);
        });
        await Check(observing: true, active: false);
        await server.WaitPost(() => admins.ReAdmin(session));
        await Check(observing: true, active: true);
        await server.WaitPost(() => admins.DeAdmin(session));
        await Check(observing: true, active: false);
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(session, body));
        await Check(observing: false, active: false);
        await server.WaitPost(() => cfg.SetCVar(CCVars.DebugCoordinatesAdminOnly, true));
        await Check(observing: false, active: false, adminOnly: true);
        await client.WaitAssertion(() =>
        {
            window.UpdateState(new NavInterfaceState(256, null, null, new(), default) { HideCoords = true });
            CheckSignature(radar, iff, false);
            window.Close();
        });
        await pair.CleanReturnAsync();
    }

    private static void CheckSignature(ShuttleNavControl radar, IFFComponent iff, bool showCoordinates)
    {
        var size = new Vector2(640, 480);
        radar.Measure(size);
        radar.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
        Assert.That(radar.PixelWidth, Is.Positive);
        Assert.That(radar.PixelHeight, Is.Positive);
        var handle = new Mock<DrawingHandleScreen>(Texture.White).Object;
        var type = typeof(ShuttleNavControl);
        type.GetMethod("Draw", Private, null, [typeof(DrawingHandleScreen)], null)!.Invoke(radar, [handle]);
        var position = new Vector2(-23362.8f, -13225.1f);
        type.GetMethod("CollectSignature", Private)!.Invoke(radar,
            [handle, EntityUid.Invalid, (Vector2) radar.PixelSize / 2, position, 70f, "Small Unknown", Color.White, true, iff, false, null, null]);
        var signatures = (IList) type.GetField("_signatures", Private)!.GetValue(radar)!;
        Assert.That(signatures.Count, Is.EqualTo(1));
        var signature = signatures[0]!;
        string Detail(string name) => (string) signature.GetType().GetProperty(name)!.GetValue(signature);
        Assert.That(Detail("Coordinates"), Is.EqualTo(showCoordinates ? $"({position.X:0.0}, {position.Y:0.0})" : null));
        Assert.That(Detail("Main"), Does.Contain("Small Unknown").And.Contain("70"));
        Assert.That(Detail("Affiliation"), Is.Not.Empty);
        Assert.That(Detail("Track"), Does.Contain(iff.Address));
    }
}
