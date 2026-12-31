using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client.UserInterface.Systems.Ghost.Controls;
using Content.Client._DeepLagoon.WebUI;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;
using System.Numerics;
using Content.Server._NF.Bank;
using Content.Server._NF.CryoSleep;
using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Server.Ghost;
using Content.Server.Mind;
using Content.Server.Warps;
using Content.Shared.Administration;
using Content.Shared.Ghost;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Roles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class GhostTeleportTests
{
    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    [Test]
    public async Task NativeListShowsJobIconsFiltersTargetsAndClearsOnClose()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var window = new GhostTargetWindow();
            var panel = Descendants(window).OfType<TguiPanel>().Single();
            panel.SwitchToNative();
            window.OpenCentered();
            window.UpdateWarps([
                new(new NetEntity(10), "Alpha", GhostWarpKind.Dead, "MMCEmployee"),
                new(new NetEntity(11), "Beta", GhostWarpKind.Alive, "MMCEmployee", true),
                new(new NetEntity(12), "Alpha", GhostWarpKind.Ghost, "MMCEmployee"),
                new(new NetEntity(13), "Unknown", GhostWarpKind.Alive),
            ]);
            var rows = Descendants(window).Single(c => c.Name == "ButtonContainer");
            var input = Descendants(window).OfType<LineEdit>().Single(c => c.Name == "SearchBar");
            foreach (var size in new[] { new Vector2(610, 380), new Vector2(780, 730) })
            {
                window.SetSize = size;
                window.Measure(size);
                window.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
                Assert.That(rows.Width, Is.InRange(1f, size.X));
                Assert.That(Descendants(window).Single(c => c.Name == "Tabs").Width, Is.InRange(1f, size.X));
            }
            Assert.That(Descendants(rows).OfType<TextureRect>().Count(), Is.EqualTo(4));
            input.SetText("Alpha", invokeEvent: true);
            Assert.That(Descendants(rows).OfType<Label>().Count(l => l.Text == "Alpha"), Is.EqualTo(2));
            Assert.That(Descendants(rows).OfType<Label>().Any(l => l.Text == "Beta"), Is.False);
            window.Close();
            Assert.That(window.IsOpen, Is.False);
            Assert.That(Descendants(rows).OfType<TextureRect>().Any(), Is.False);
            window.Dispose();
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BodyAndVisitingGhostAreDistinctAndStoredJobsSurviveDetachment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var session = pair.Player!;
            var minds = e.System<MindSystem>();
            var ghosts = e.System<GhostSystem>();
            var mobs = e.System<MobStateSystem>();
            var body = e.SpawnEntity("MobHuman", map.GridCoords);
            var npc = e.SpawnEntity("MobHuman", map.GridCoords);
            var offline = e.SpawnEntity("MobHuman", map.GridCoords);
            e.EnsureComponent<BankCharacterComponent>(offline).User = Guid.NewGuid();
            e.EnsureComponent<PlayerJobComponent>(offline).JobPrototype = "Contractor";
            var mind = minds.GetOrCreateMind(session.UserId);
            minds.TransferTo(mind.Owner, body);
            e.System<SharedRoleSystem>().MindAddJobRole(mind.Owner, silent: true, jobPrototype: "MMCEmployee");
            mobs.ChangeMobState(body, MobState.Dead);
            var ghost = e.SpawnEntity(GameTicker.ObserverPrototypeName, map.GridCoords);
            minds.Visit(mind.Owner, ghost);
            var list = ghosts.CollectWarps(EntityUid.Invalid);
            var corpse = list.Single(t => t.Entity == e.GetNetEntity(body));
            Assert.That(corpse.Kind, Is.EqualTo(GhostWarpKind.Dead));
            Assert.That(corpse.JobId, Is.EqualTo("MMCEmployee"));
            Assert.That(corpse.Disconnected, Is.False);
            var observer = list.Single(t => t.Entity == e.GetNetEntity(ghost));
            Assert.That(observer.IsGhost, Is.True);
            Assert.That(observer.JobId, Is.EqualTo(corpse.JobId));
            Assert.That(list.Any(t => t.Entity == e.GetNetEntity(npc)), Is.False);
            Assert.That(ghosts.CollectWarps(ghost).Any(t => t.Entity == observer.Entity), Is.False);
            foreach (var state in new[] { MobState.Alive, MobState.Critical, MobState.Dead })
            {
                mobs.ChangeMobState(offline, state);
                var target = ghosts.CollectWarps(ghost).Single(t => t.Entity == e.GetNetEntity(offline));
                Assert.That(target.Disconnected, Is.True);
                Assert.That(target.Kind.ToString(), Is.EqualTo(state.ToString()));
                Assert.That(target.JobId, Is.EqualTo("Contractor"));
            }
            var deletedId = e.GetNetEntity(offline);
            e.DeleteEntity(offline);
            Assert.That(ghosts.CollectWarps(ghost).Any(t => t.Entity == deletedId), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyAnActiveAdminWithAGhostRightsCanRequestTargetsAndWarp()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        EntityUid ghost = default;
        NetEntity destination = default;
        GhostWarpsResponseEvent response = null;
        AdminData admin = null;
        Vector2 start = default;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var admins = pair.Server.ResolveDependency<IAdminManager>();
            admin = admins.GetAdminData(pair.Player!);
            Assert.That(admin, Is.Not.Null);
            ghost = e.SpawnEntity(GameTicker.ObserverPrototypeName, map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Player!, ghost);
            var point = e.SpawnEntity(null, map.GridCoords.Offset(new Vector2(30, 0)));
            e.AddComponent<WarpPointComponent>(point);
            destination = e.GetNetEntity(point);
            start = e.System<SharedTransformSystem>().GetWorldPosition(ghost);
            admin.Flags = AdminFlags.Debug;
        });
        await pair.RunTicksSync(10);
        await pair.Client.WaitPost(() => pair.Client.EntMan.System<Content.Client.Ghost.GhostSystem>().GhostWarpsResponse += msg => response = msg);
        async Task Request()
        {
            await pair.Client.WaitPost(() =>
            {
                var network = pair.Client.EntMan.EntityNetManager!;
                network.SendSystemNetworkMessage(new GhostWarpsRequestEvent());
                network.SendSystemNetworkMessage(new GhostWarpToTargetRequestEvent(destination));
            });
            await pair.RunTicksSync(10);
        }

        await Request();
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(response, Is.Null);
            Assert.That(pair.Server.EntMan.System<SharedTransformSystem>().GetWorldPosition(ghost), Is.EqualTo(start));
            admin.Flags = AdminFlags.Admin;
        });
        await Request();
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(response, Is.Not.Null);
            Assert.That(response.Warps.Any(t => t.Entity == destination && t.IsWarpPoint), Is.True);
            Assert.That(pair.Server.EntMan.System<SharedTransformSystem>().GetWorldPosition(ghost), Is.Not.EqualTo(start));
            pair.Server.ResolveDependency<IAdminManager>().DeAdmin(pair.Player!);
        });
        response = null;
        await Request();
        Assert.That(response, Is.Null);
        await pair.CleanReturnAsync();
    }
}
