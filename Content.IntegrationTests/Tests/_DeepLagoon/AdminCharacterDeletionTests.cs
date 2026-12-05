using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Numerics;
using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.EUI;
using Content.Server._Corvax.Respawn;
using Content.Server._NF.CryoSleep;
using Content.Server.Mind;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Administration;
using Content.Shared.Verbs;
using Content.Shared._NF.CCVar;
using Robust.Server.Console;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;
using Robust.Shared.Localization;
using Robust.Shared.ViewVariables;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class AdminCharacterDeletionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task AdminConsoleDeletionReleasesTheSameProfileAndCooldown(bool dead)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var player = pair.Server.PlayerMan.Sessions.Single();
            var body = em.SpawnEntity("MobHuman", map.GridCoords);
            em.System<MindSystem>().TransferTo(em.System<MindSystem>().GetOrCreateMind(player.UserId).Owner, body);
            var cryo = em.System<CryoSleepSystem>();
            var identity = cryo.GetRoundCharacterId(player.UserId, 0);
            cryo.RegisterCharacterSlot(body, player.UserId, 0);
            if (dead) em.System<MobStateSystem>().ChangeMobState(body, MobState.Dead);
            Assert.That(cryo.GetCharacterSpawnBlock(player.UserId, 0), Is.Not.Null);
            SetCooldown(em.System<RespawnSystem>(), player.UserId, pair.Server.ResolveDependency<IGameTiming>().CurTime + TimeSpan.FromMinutes(10));
            pair.Server.ResolveDependency<IServerConsoleHost>().ExecuteCommand(player, $"delete {em.GetNetEntity(body)}");
            Assert.That(em.Deleted(body), Is.True, "The real administrator command must delete the original body");
            Assert.That(cryo.GetCharacterSpawnBlock(player.UserId, 0), Is.Null,
                "Administrative deletion must release this profile, including when its old body died first");
            Assert.That(cryo.GetRoundCharacterId(player.UserId, 0), Is.EqualTo(identity), "Do not replace the character's persistent profile identity");
            Assert.That(em.System<RespawnSystem>().GetRespawnTime(player.UserId), Is.EqualTo(TimeSpan.Zero));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("panel")]
    [TestCase("verb")]
    public async Task PlayerPanelAndVerbDeletionReleaseTheProfile(string route)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var player = pair.Server.PlayerMan.Sessions.Single();
            var body = em.SpawnEntity("MobHuman", map.GridCoords);
            em.System<MindSystem>().TransferTo(em.System<MindSystem>().GetOrCreateMind(player.UserId).Owner, body);
            var cryo = em.System<CryoSleepSystem>();
            cryo.RegisterCharacterSlot(body, player.UserId, 0);
            SetCooldown(em.System<RespawnSystem>(), player.UserId, TimeSpan.FromDays(1));
            if (route == "panel")
            {
                var panel = new PlayerPanelEui(new LocatedPlayerData(player.UserId, null, null, player.Name, null, default));
                typeof(BaseEui).GetProperty(nameof(BaseEui.Player))!.SetValue(panel, player);
                panel.HandleMessage(new PlayerPanelDeleteMessage());
            }
            else
            {
                var verb = em.System<SharedVerbSystem>().GetLocalVerbs(body, body, typeof(Verb))
                    .Single(verb => verb.Text == Loc.GetString("delete-verb-get-data-text"));
                Assert.That(verb.ConfirmationPopup, Is.True);
                verb.Act!();
            }
            Assert.That(em.Deleted(body), Is.True);
            Assert.That(cryo.GetCharacterSpawnBlock(player.UserId, 0), Is.Null);
            Assert.That(em.System<RespawnSystem>().GetRespawnTime(player.UserId), Is.EqualTo(TimeSpan.Zero));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("server-console")]
    [TestCase("queued-console")]
    [TestCase("vv")]
    [TestCase("vv-queued")]
    public async Task VvAndServerConsolePreserveDeletionProvenance(string route)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        var owner = pair.Player!.UserId;
        EntityUid body = default;
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            body = em.SpawnEntity("MobHuman", map.GridCoords);
            var cryo = em.System<CryoSleepSystem>();
            cryo.RegisterCharacterSlot(body, owner, 0);
            SetCooldown(em.System<RespawnSystem>(), owner, TimeSpan.FromDays(1));
            var host = pair.Server.ResolveDependency<IServerConsoleHost>();
            Assert.That(host.IsExecutingCommand, Is.False);
            if (route == "server-console")
                host.ExecuteCommand($"delete {em.GetNetEntity(body)}");
            else if (route == "queued-console")
            {
                const string command = "t15_test_queue_delete";
                host.RegisterCommand(command, "Test fixture", "", (_, _, _) =>
                {
                    Assert.That(host.IsExecutingCommand, Is.True);
                    host.ExecuteCommand("help help"); // Nested execution must restore the outer scope.
                    Assert.That(host.IsExecutingCommand, Is.True);
                    em.QueueDeleteEntity(body);
                });
                try { host.ExecuteCommand(command); }
                finally { host.UnregisterCommand(command); }
            }
            else
            {
                var vv = pair.Server.ResolveDependency<IViewVariablesManager>();
                var path = $"/entity/{body}/" + (route == "vv" ? "Delete" : "QueueDelete");
                Assert.That(vv.ResolvePath(path), Is.Not.Null);
                Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Not.Null,
                    "Looking at a deletion path must not release a living character");
                vv.InvokePath(path, "");
            }
            Assert.That(host.IsExecutingCommand, Is.False);
            if (route.EndsWith("queued") || route == "queued-console")
                Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Not.Null,
                    "A queue request must not release the character before actual deletion");
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(pair.Server.EntMan.Deleted(body), Is.True);
            Assert.That(pair.Server.EntMan.System<CryoSleepSystem>().GetCharacterSpawnBlock(owner, 0), Is.Null);
            Assert.That(pair.Server.EntMan.System<RespawnSystem>().GetRespawnTime(owner), Is.EqualTo(TimeSpan.Zero));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OrdinaryBodyDestructionKeepsTheLockAndCooldown(bool dead)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var owner = pair.Server.PlayerMan.Sessions.Single().UserId;
            var cryo = em.System<CryoSleepSystem>();
            var body = em.SpawnEntity("MobHuman", map.GridCoords);
            cryo.RegisterCharacterSlot(body, owner, 0);
            if (dead) em.System<MobStateSystem>().ChangeMobState(body, MobState.Dead);
            var until = TimeSpan.FromDays(1);
            SetCooldown(em.System<RespawnSystem>(), owner, until);
            em.DeleteEntity(body);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0),
                Is.EqualTo(dead ? "cryo-character-dead" : "cryo-character-already-played"));
            Assert.That(em.System<RespawnSystem>().GetRespawnTime(owner), Is.EqualTo(until));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeletingAnOldCopyDoesNotUnlockANewerBodyOrAnotherProfile()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var owner = pair.Server.PlayerMan.Sessions.Single().UserId;
            var cryo = em.System<CryoSleepSystem>();
            var old = em.SpawnEntity("MobHuman", map.GridCoords);
            var current = em.SpawnEntity("MobHuman", map.GridCoords);
            var other = em.SpawnEntity("MobHuman", map.GridCoords);
            cryo.RegisterCharacterSlot(old, owner, 0);
            cryo.RegisterCharacterSlot(current, owner, 0);
            cryo.RegisterCharacterSlot(other, owner, 1);
            SetCooldown(em.System<RespawnSystem>(), owner, TimeSpan.FromDays(1));
            cryo.DeleteAdministratively(old);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Not.Null);
            Assert.That(em.System<RespawnSystem>().GetRespawnTime(owner), Is.EqualTo(TimeSpan.FromDays(1)));
            cryo.DeleteAdministratively(current);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Null);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 1), Is.Not.Null);
            var replacement = em.SpawnEntity("MobHuman", map.GridCoords);
            cryo.RegisterCharacterSlot(replacement, owner, 0);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Not.Null,
                "The released profile must become locked again as soon as its replacement enters the round");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AdministrativeDeletionOfStoredBodyRemovesItsWakeupEntry()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(NFCCVars.CryoReturnEnabled, true);
            var em = pair.Server.EntMan;
            var owner = pair.Server.PlayerMan.Sessions.Single().UserId;
            var cryo = em.System<CryoSleepSystem>();
            var body = em.SpawnEntity("MobHuman", map.GridCoords);
            var pod = em.SpawnEntity("MachineCryoSleepPod", map.GridCoords);
            em.System<MindSystem>().TransferTo(em.System<MindSystem>().GetOrCreateMind(owner).Owner, body);
            cryo.RegisterCharacterSlot(body, owner, 0);
            Assert.That(cryo.InsertBody(body, em.GetComponent<CryoSleepComponent>(pod), false), Is.True);
            cryo.AcceptCryoSleep(body, pod);
            Assert.That(cryo.HasCryosleepingBody(owner), Is.True);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.EqualTo("cryo-character-already-stored"));
            cryo.DeleteAdministratively(body);
            Assert.That(cryo.HasCryosleepingBody(owner), Is.False);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NonAdminVictimKeepsNormalDeathCooldownButNotTheAdministrativeOne()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var player = pair.Server.PlayerMan.Sessions.Single();
            pair.Server.ResolveDependency<IAdminManager>().DeAdmin(player);
            var respawn = em.System<RespawnSystem>();
            typeof(RespawnSystem).GetField("_respawnTime", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(respawn, 120f);
            var cryo = em.System<CryoSleepSystem>();
            var minds = em.System<MindSystem>();
            var body = em.SpawnEntity("MobHuman", map.GridCoords);
            minds.TransferTo(minds.GetOrCreateMind(player.UserId).Owner, body);
            cryo.RegisterCharacterSlot(body, player.UserId, 0);
            pair.Server.ResolveDependency<IServerConsoleHost>().ExecuteCommand($"delete {em.GetNetEntity(body)}");
            Assert.That(cryo.GetCharacterSpawnBlock(player.UserId, 0), Is.Null);
            Assert.That(respawn.GetRespawnTime(player.UserId), Is.EqualTo(TimeSpan.Zero),
                "Mind removal must finish before administrative deletion clears its cooldown");
            var replacement = em.SpawnEntity("MobHuman", map.GridCoords);
            minds.TransferTo(minds.GetOrCreateMind(player.UserId).Owner, replacement);
            cryo.RegisterCharacterSlot(replacement, player.UserId, 0);
            em.DeleteEntity(replacement);
            Assert.That(cryo.GetCharacterSpawnBlock(player.UserId, 0), Is.Not.Null);
            Assert.That(respawn.GetRespawnTime(player.UserId),
                Is.GreaterThan(pair.Server.ResolveDependency<IGameTiming>().CurTime),
                "Ordinary destruction must continue to apply the actual mind-removal cooldown");
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task QueuedParentDeletionOnlyReleasesBodiesItActuallyDeletes(bool rescued)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        var map = await pair.CreateTestMap();
        var owner = pair.Player!.UserId;
        EntityUid body = default;
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var parent = em.SpawnEntity(null, map.GridCoords);
            body = em.SpawnEntity("MobHuman", new EntityCoordinates(parent, Vector2.Zero));
            em.System<CryoSleepSystem>().RegisterCharacterSlot(body, owner, 0);
            var vv = pair.Server.ResolveDependency<IViewVariablesManager>();
            vv.InvokePath($"/entity/{parent}/QueueDelete", "");
            if (rescued) em.System<SharedTransformSystem>().SetCoordinates(body, map.GridCoords);
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var cryo = em.System<CryoSleepSystem>();
            Assert.That(em.Deleted(body), Is.EqualTo(!rescued));
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0) == null, Is.EqualTo(!rescued));
            if (!rescued) return;
            em.DeleteEntity(body);
            Assert.That(cryo.GetCharacterSpawnBlock(owner, 0), Is.Not.Null,
                "Escaping an administrative parent deletion must not exempt a later ordinary body destruction");
        });
        await pair.CleanReturnAsync();
    }

    private static void SetCooldown(RespawnSystem respawn, Robust.Shared.Network.NetUserId player, TimeSpan until)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(RespawnSystem).GetNestedType("RespawnData", BindingFlags.NonPublic)!;
        var data = Activator.CreateInstance(type)!;
        type.GetField("RespawnTime")!.SetValue(data, until);
        ((IDictionary)typeof(RespawnSystem).GetField("_respawnInfo", flags)!.GetValue(respawn)!)[player] = data;
    }
}
