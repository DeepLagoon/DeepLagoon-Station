using System;
using System.Linq;
using System.Reflection;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Bank;
using Content.Server._NF.CryoSleep;
using Content.Server.GameTicking;
using Content.Server.Ghost;
using Content.Server.Mind;
using Content.Server.Preferences.Managers;
using Content.Shared.CCVar;
using Content.Shared.Mind;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;
using static Content.Shared._NF.CryoSleep.SharedCryoSleepSystem;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CryoParkingIdentityTests
{
    [TestCase("Contractor", "Brigmedic")]
    [TestCase("Brigmedic", "Contractor")]
    public async Task LobbyObserveAndCryoReturnRestoreTheBodyJobAndParkingAccess(string job, string otherJob)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var session = pair.Server.PlayerMan.Sessions.Single();
            var minds = e.System<MindSystem>();
            var roles = e.System<SharedRoleSystem>();
            var jobs = e.System<SharedJobSystem>();
            var prefs = pair.Server.ResolveDependency<IServerPreferencesManager>();
            var tasks = pair.Server.ResolveDependency<ITaskManager>();
            var original = prefs.GetPreferences(session.UserId);
            var otherSlot = original.SelectedCharacterIndex == 0 ? 1 : 0;
            var save = prefs.SetProfile(session.UserId, otherSlot,
                ((HumanoidCharacterProfile)original.SelectedCharacter).WithName("Another lobby character"));
            tasks.BlockWaitOnTask(save); save.GetAwaiter().GetResult();
            var body = e.SpawnEntity("MobHuman", map.GridCoords);
            var mind = minds.GetOrCreateMind(session.UserId);
            minds.TransferTo(mind.Owner, body);
            roles.MindAddJobRole(mind.Owner, silent: true, jobPrototype: job);
            var bank = e.System<BankSystem>();
            Assert.That(bank.TryGetCharacter(session, out _, out _, out _), Is.True);
            var identity = e.GetComponent<BankCharacterComponent>(body);
            var originalCharacterSlot = identity.Slot;
            var parking = e.System<ParkingSystem>();
            var ship = new ParkingShuttleComponent
            {
                OwnerAccount = identity.User, ParkingProfile = identity.Profile,
                OriginFaction = parking.GetParkingOriginFaction(body), Parked = true,
            };
            Assert.That(e.GetComponent<PlayerJobComponent>(body).JobPrototype!.Value.Id, Is.EqualTo(job));
            Assert.DoesNotThrow(() => parking.ValidateParkingOrigin(body, ship));
            var pod = e.SpawnEntity("MachineCryoSleepPod", map.GridCoords);
            var cryo = e.System<CryoSleepSystem>();
            cryo.RegisterCharacterSlot(body, session.UserId, originalCharacterSlot);
            for (var cycle = 0; cycle < 2; cycle++)
            {
                if (cycle == 1)
                    e.GetComponent<PlayerJobComponent>(body).JobPrototype = otherJob;
                // Cryo must refresh a stale body cache from the actual job, not restore an old faction.
                Assert.That(cryo.InsertBody(body, e.GetComponent<CryoSleepComponent>(pod), false), Is.True);
                cryo.AcceptCryoSleep(body, pod);
                Assert.That(
                    cryo.GetCharacterSpawnBlock(session.UserId, originalCharacterSlot),
                    Is.EqualTo("cryo-character-already-stored"));
                Assert.That(
                    cryo.GetCharacterSpawnBlock(session.UserId, otherSlot),
                    Is.Null);
                Assert.That(e.GetComponent<PlayerJobComponent>(body).JobPrototype!.Value.Id, Is.EqualTo(job));
                var ticker = e.System<GameTicker>();
                ticker.Respawn(session); // Discard the original job mind, as when returning to the lobby.
                prefs.GetType().GetMethod("HandleSelectCharacterMessage", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(prefs, [new MsgSelectCharacter { SelectedCharacterIndex = otherSlot, MsgChannel = session.Channel }]);
                ticker.JoinAsObserver(session);
                var observer = minds.GetOrCreateMind(session.UserId);
                if (cycle == 0)
                    Assert.That(jobs.MindTryGetJob(observer.Owner, out _), Is.False);
                else
                {
                    // Returning to a stored body must also replace another character's job.
                    roles.MindAddJobRole(observer.Owner, silent: true, jobPrototype: otherJob);
                    Assert.That(jobs.MindHasJobWithId(observer.Owner, otherJob), Is.True);
                }
                Assert.That(cryo.TryReturnToBody(observer.Comp), Is.EqualTo(ReturnToBodyStatus.Success));
                Assert.That(session.AttachedEntity, Is.EqualTo(body));
                Assert.That(observer.Comp.CharacterName, Is.EqualTo(e.GetComponent<MetaDataComponent>(body).EntityName));
                Assert.That(
                    cryo.GetCharacterSpawnBlock(session.UserId, originalCharacterSlot),
                    Is.EqualTo("cryo-character-already-played"));
                Assert.That(jobs.MindHasJobWithId(observer.Owner, job), Is.True);
                Assert.That(roles.MindHasRole<ObserverRoleComponent>(observer.Owner), Is.False);
                Assert.That(prefs.GetPreferences(session.UserId).SelectedCharacterIndex, Is.EqualTo(otherSlot));
                Assert.That(e.GetComponent<BankCharacterComponent>(body).Profile, Is.EqualTo(ship.ParkingProfile));
                Assert.That(bank.TryGetCharacter(session, out _, out _, out var returnedSlot), Is.True);
                Assert.That(returnedSlot, Is.EqualTo(originalCharacterSlot));
                Assert.DoesNotThrow(() => parking.ValidateParkingOrigin(body, ship));
                var profile = ship.ParkingProfile;
                ship.ParkingProfile++;
                Assert.Throws<InvalidOperationException>(() => parking.ValidateParkingOrigin(body, ship));
                ship.ParkingProfile = profile;
                roles.MindAddJobRole(observer.Owner, silent: true, jobPrototype: otherJob);
                Assert.Throws<InvalidOperationException>(() => parking.ValidateParkingOrigin(body, ship));
                roles.MindAddJobRole(observer.Owner, silent: true, jobPrototype: job);
                Assert.DoesNotThrow(() => parking.ValidateParkingOrigin(body, ship));
                Assert.That(cryo.EjectBody(pod), Is.True);
            }
        });
        await pair.CleanReturnAsync();
    }
}
