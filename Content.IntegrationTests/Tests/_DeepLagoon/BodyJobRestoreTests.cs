using System.Linq;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Bank;
using Content.Server._NF.CryoSleep;
using Content.Server.GameTicking;
using Content.Server.Ghost;
using Content.Server.Mind;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class BodyJobRestoreTests
{
    [SetUp]
    public void InitializeSqliteProvider()
    {
#if USE_SYSTEM_SQLITE
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#else
        SQLitePCL.Batteries_V2.Init();
#endif
    }

    [TestCase("MMCLiason", "MMCLiason", null)]
    [TestCase("MMCLiason", "MMCLiason", "MMCLiason")]
    [TestCase("MMCLiason", "Brigmedic", "Contractor")]
    [TestCase("Contractor", "MMCLiason", "Contractor")]
    public async Task RespawnObserveAndControlMobRestoreTheLastBodyJob(
        string originalJob, string lastJob, string incomingJob)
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
            var parking = e.System<ParkingSystem>();
            var ticker = e.System<GameTicker>();
            var body = e.SpawnEntity("MobHuman", map.GridCoords);
            var mind = minds.GetOrCreateMind(session.UserId);
            minds.TransferTo(mind.Owner, body);
            Assert.That(e.System<BankSystem>().TryGetCharacter(session, out _, out _, out _), Is.True);
            roles.MindAddJobRole(mind.Owner, silent: true, jobPrototype: originalJob);
            var identity = e.GetComponent<BankCharacterComponent>(body);
            var profile = identity.Profile;

            // Job replacements do not always refresh PlayerJobComponent. The detach
            // must capture the actual latest server role before respawn wipes the mind.
            roles.MindAddJobRole(mind.Owner, silent: true, jobPrototype: lastJob);
            e.GetComponent<PlayerJobComponent>(body).JobPrototype = originalJob;
            var ship = new ParkingShuttleComponent
            {
                OwnerAccount = identity.User, ParkingProfile = profile,
                OriginFaction = parking.GetParkingOriginFaction(body), Vessel = "MieyoNoble",
            };

            for (var cycle = 0; cycle < 2; cycle++)
            {
                ticker.Respawn(session);
                Assert.That(e.GetComponent<PlayerJobComponent>(body).JobPrototype!.Value.Id, Is.EqualTo(lastJob));
                ticker.JoinAsObserver(session);
                mind = minds.GetOrCreateMind(session.UserId);
                Assert.That(roles.MindHasRole<ObserverRoleComponent>(mind.Owner), Is.True);
                if (incomingJob != null)
                    roles.MindAddJobRole(mind.Owner, silent: true, jobPrototype: incomingJob);
                roles.MindAddRole(mind.Owner, "MindRoleTraitor", silent: true);
                var antagRoles = mind.Comp.MindRoles.Where(role =>
                    e.GetComponent<MindRoleComponent>(role).Antag).ToArray();
                Assert.That(antagRoles, Is.Not.Empty);

                minds.ControlMob(session.UserId, body);

                Assert.That(session.AttachedEntity, Is.EqualTo(body));
                Assert.That(jobs.MindHasJobWithId(mind.Owner, lastJob), Is.True);
                Assert.That(roles.MindHasRole<ObserverRoleComponent>(mind.Owner), Is.False);
                Assert.That(e.GetComponent<BankCharacterComponent>(body).Profile, Is.EqualTo(profile));
                Assert.DoesNotThrow(() => parking.ValidateParkingOrigin(body, ship));
                Assert.That(mind.Comp.MindRoles.Where(role => e.HasComponent<JobRoleComponent>(role)).Count(), Is.EqualTo(1));
                Assert.That(antagRoles.All(role => mind.Comp.MindRoles.Contains(role)), Is.True);

                // Repeated administrative return and a normal ghost visit keep the
                // same job entity rather than adding duplicate roles.
                var jobRole = mind.Comp.MindRoles.Single(role => e.HasComponent<JobRoleComponent>(role));
                minds.ControlMob(session.UserId, body);
                var ghost = e.SpawnEntity(GameTicker.ObserverPrototypeName, map.GridCoords);
                minds.Visit(mind.Owner, ghost);
                minds.ControlMob(session.UserId, body);
                Assert.That(session.AttachedEntity, Is.EqualTo(body));
                Assert.That(mind.Comp.MindRoles.Single(role => e.HasComponent<JobRoleComponent>(role)), Is.EqualTo(jobRole));
                Assert.DoesNotThrow(() => parking.ValidateParkingOrigin(body, ship));
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false, "MMCLiason")]
    [TestCase(true, "MissingBodyJob")]
    [TestCase(true, null)]
    public async Task ForeignBodiesAndUnknownJobsDoNotGrantRoles(bool ownBody, string storedJob)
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
            e.System<GameTicker>().JoinAsObserver(session);
            var mind = minds.GetOrCreateMind(session.UserId);
            roles.MindAddJobRole(mind.Owner, silent: true, jobPrototype: "Contractor");
            var body = e.SpawnEntity("MobHuman", map.GridCoords);
            var owner = e.EnsureComponent<BankCharacterComponent>(body);
            owner.User = ownBody ? session.UserId.UserId : Guid.NewGuid();
            owner.Profile = 42;
            e.EnsureComponent<PlayerJobComponent>(body).JobPrototype = storedJob;

            minds.ControlMob(session.UserId, body);

            Assert.That(jobs.MindHasJobWithId(mind.Owner, "Contractor"), Is.True);
            Assert.That(roles.MindHasRole<ObserverRoleComponent>(mind.Owner), Is.True);
            Assert.That(e.GetComponent<PlayerJobComponent>(body).JobPrototype?.Id, Is.EqualTo(storedJob));
            minds.TransferTo(mind.Owner, null, createGhost: false);
            if (!ownBody)
                Assert.That(e.GetComponent<PlayerJobComponent>(body).JobPrototype?.Id, Is.EqualTo(storedJob),
                    "Leaving a foreign body must not overwrite its saved job with the visitor's job.");
        });
        await pair.CleanReturnAsync();
    }
}
