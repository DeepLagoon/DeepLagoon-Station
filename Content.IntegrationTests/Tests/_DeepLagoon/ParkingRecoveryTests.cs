#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Bank;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Moq;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingRecoveryTests : RobustIntegrationTest
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private async Task<ServerIntegrationInstance> StartParkingRecoveryServer()
    {
        var options = new ServerIntegrationOptions
        {
            ContentStart = true, LoadTestAssembly = false,
            ContentAssemblies = PoolManager.Instance.ServerAssemblies,
            Options = new() { LoadConfigAndUserData = false },
        };
        foreach (var (name, value) in PoolManager.Instance.DefaultCvars) options.CVarOverrides[name] = value;
        var server = StartServer(options);
        await server.WaitIdleAsync();
        return server;
    }

    [TestCase("GFIlmus", false, false)]
    [TestCase("Senkusha", false, false)]
    [TestCase("Senkusha", true, false)]
    [TestCase("Senkusha", false, true)]
    public async Task LegacyRootRestoresToItsAccountWithoutFactionModelGateButRejectsAnotherAccount(string vessel, bool wrongOwner, bool jobless)
    {
        var server = await StartParkingRecoveryServer();
        var session = await server.AddDummySession();
        Task<(StoredShuttle Ship, int SourceProfile, bool Legacy)> pending = default!;
        StoredShuttle saved = default!;
        ParkingSystem parking = default!; object context = default!;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            var actor = e.SpawnEntity("MobHumanDummy", new EntityCoordinates(e.System<SharedMapSystem>().CreateMap(), System.Numerics.Vector2.Zero));
            var owner = session.UserId.UserId;
            var character = e.EnsureComponent<BankCharacterComponent>(actor); character.User = owner; character.Profile = 777;
            var mind = e.System<SharedMindSystem>().CreateMind(null); e.System<SharedMindSystem>().TransferTo(mind, actor);
            if (!jobless) e.System<SharedRoleSystem>().MindAddJobRole(mind, silent: true, jobPrototype: "Contractor");
            parking = e.System<ParkingSystem>();
            var database = new Mock<IServerDbManager>();
            database.Setup(db => db.CanReassignRecoveryProfile(owner, 0, 777)).ReturnsAsync(true);
            typeof(ParkingSystem).GetField("_database", Private)!.SetValue(parking, database.Object);
            var id = Guid.NewGuid(); var rootOwner = wrongOwner ? Guid.NewGuid() : owner;
            var yaml = $"grids: [1]\nentities:\n- proto: ''\n  entities:\n  - uid: 1\n    components:\n    - type: ParkingShuttle\n      identity: {id}\n      owner: {rootOwner}\n      vessel: {vessel}\n";
            saved = new(id, "legacy", "owner", 1, 100, yaml, ParkingStore.Hash(yaml));
            var contextType = typeof(ParkingSystem).GetNestedType("Context", BindingFlags.NonPublic)!;
            context = Activator.CreateInstance(contextType, Private | BindingFlags.Public, null,
                new object[] { actor, actor, actor, session, 0 }, null)!;
            pending = (Task<(StoredShuttle, int, bool)>) typeof(ParkingSystem).GetMethod("PrepareStoredParkingRecovery", Private)!.Invoke(parking, new[] { context, saved })!;
        });
        await PoolManager.WaitUntil(server, () => pending.IsCompleted);
        if (wrongOwner) Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        else
        {
            var result = await pending;
            Assert.That((result.Ship.OwnerProfile, result.SourceProfile, result.Legacy), Is.EqualTo((777, 0, true)));
            Assert.That(result.Ship.Vessel, Is.EqualTo(vessel));
            if (!jobless) Assert.That(result.Ship.OriginFaction, Is.Not.Null.And.Not.Empty);
            Assert.That(saved.OwnerProfile, Is.Zero, "Preparation must not rewrite the durable snapshot before publication.");
            await server.WaitAssertion(() =>
            {
                var delivered = new ParkingShuttleComponent { OwnerAccount = session.UserId.UserId,
                    ParkingProfile = result.Ship.OwnerProfile, OriginFaction = result.Ship.OriginFaction, Vessel = vessel };
                var validate = typeof(ParkingSystem).GetMethod("ValidateRecoveryDeliveryOrigin", Private)!;
                Assert.DoesNotThrow(() => validate.Invoke(parking, new[] { context, delivered, (object) true }),
                    "Authorized legacy delivery must not regain the faction gate at publication, even without a job.");
                delivered.OwnerAccount = Guid.NewGuid();
                Assert.That(Assert.Throws<TargetInvocationException>(() => validate.Invoke(parking, new[] { context, delivered, (object) true }))!.InnerException,
                    Is.TypeOf<InvalidOperationException>());
            });
        }
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public async Task DeletedFreeParkingProfileCanFollowItsAccountButExistingProfileRemainsIsolated(bool deleted, bool afterCrash)
    {
        var server = await StartParkingRecoveryServer(); var session = await server.AddDummySession();
        Task pending = default!; object context = default!; ParkingSystem parking = default!; FreeParkingSnapshot saved = default!;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan; parking = e.System<ParkingSystem>(); var owner = session.UserId.UserId;
            var actor = e.SpawnEntity("MobHumanDummy", new EntityCoordinates(e.System<SharedMapSystem>().CreateMap(), System.Numerics.Vector2.Zero));
            var character = e.EnsureComponent<BankCharacterComponent>(actor); character.User = owner; character.Profile = 777;
            var mind = e.System<SharedMindSystem>().CreateMind(null); e.System<SharedMindSystem>().TransferTo(mind, actor);
            e.System<SharedRoleSystem>().MindAddJobRole(mind, silent: true, jobPrototype: "Contractor");
            var database = new Mock<IServerDbManager>();
            database.Setup(db => db.CanReassignRecoveryProfile(owner, 456, 777)).ReturnsAsync(deleted);
            typeof(ParkingSystem).GetField("_database", Private)!.SetValue(parking, database.Object);
            saved = new(Guid.NewGuid(), owner, 13, Guid.NewGuid(), "ship", "owner", 1, 100, "hash", 456, parking.GetParkingOriginFaction(actor), "GFIlmus",
                SavedShift: afterCrash ? Guid.NewGuid() : (Guid)typeof(ParkingSystem).GetField("_shift", Private)!.GetValue(parking)!);
            var recovered = (Dictionary<Guid, FreeParkingSnapshot>) typeof(ParkingSystem).GetField("_freeParkingRecovered", Private)!.GetValue(parking)!;
            if (afterCrash) typeof(ParkingSystem).GetMethod("ImportFreeParkingIndex", Private)!.Invoke(parking, new object[] { new[] { saved } });
            else recovered.Add(saved.Identity, saved);
            var contextType = typeof(ParkingSystem).GetNestedType("Context", BindingFlags.NonPublic)!;
            context = Activator.CreateInstance(contextType, Private | BindingFlags.Public, null, new object[] { actor, actor, actor, session, 0 }, null)!;
            pending = (Task) typeof(ParkingSystem).GetMethod("PrepareParkingProfileRecovery", Private)!.Invoke(parking, new[] { context })!;
        });
        await PoolManager.WaitUntil(server, () => pending.IsCompleted); await pending;
        await server.WaitAssertion(() =>
        {
            var selected = (FreeParkingSnapshot?) typeof(ParkingSystem).GetMethod("RecoverableParking", Private)!.Invoke(parking, new[] { context });
            Assert.That(selected?.Identity, Is.EqualTo(deleted ? saved.Identity : (Guid?) null));
            Assert.That(saved.Profile, Is.EqualTo(456));
            var reservations = new Dictionary<Guid, string>();
            typeof(ParkingSystem).GetField("_freeParkingIndex", Private)!.SetValue(parking, null);
            Assert.That((bool)typeof(ParkingSystem).GetMethod("TryCopyFreeParkingVesselReservations", Private)!.Invoke(parking, new object[] { reservations })!, Is.True);
            Assert.That(reservations[saved.Identity], Is.EqualTo("GFIlmus"), "Unloaded/crash-recovered parking still reserves the fleet slot.");
            if (afterCrash)
            {
                var accepted = typeof(ParkingSystem).GetMethod("CurrentFreeParking", Private)!;
                Assert.That((bool)accepted.Invoke(parking, new object[] { saved })!, Is.True);
                Assert.That((bool)accepted.Invoke(parking, new object[] { saved with { Revision = Guid.NewGuid() } })!, Is.False,
                    "Importing a crash revision cannot authorize a different snapshot.");
                ((Dictionary<Guid, Guid>)typeof(ParkingSystem).GetField("_freeParkingCrashRevisions", Private)!.GetValue(parking)!).Clear();
                Assert.That((bool)accepted.Invoke(parking, new object[] { saved })!, Is.False,
                    "The normal round boundary clears crash-import access.");
            }
        });
    }
}
