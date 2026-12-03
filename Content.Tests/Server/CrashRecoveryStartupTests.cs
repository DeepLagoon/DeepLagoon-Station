using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._DeepLagoon.Apartments;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class CrashRecoveryStartupTests
{
    [Test]
    public void LegacyParkingOwnershipProofUsesOnlyTheHashedGridRoot()
    {
        var owner = Guid.NewGuid(); var identity = Guid.NewGuid(); var passenger = Guid.NewGuid();
        var yaml = $"grids: [1]\nentities:\n- proto: ''\n  entities:\n  - uid: 1\n    components:\n    - type: ParkingShuttle\n      identity: {identity}\n      owner: {owner}\n  - uid: 2\n    components:\n    - type: ParkingShuttle\n      identity: {Guid.NewGuid()}\n      owner: {passenger}\n";
        var saved = new StoredShuttle(identity, "legacy", "owner", 1, 100, yaml, ParkingStore.Hash(yaml));
        Assert.That(ParkingStore.ReadStoredOwnership(saved), Is.EqualTo((owner, identity)));
        Assert.That(ParkingStore.ReadStoredOwnership(saved with { Checksum = "wrong" }), Is.EqualTo((Guid.Empty, Guid.Empty)));
        var withoutRoot = yaml.Replace("grids: [1]", "grids: [99]");
        Assert.That(ParkingStore.ReadStoredOwnership(saved with { Grid = withoutRoot, Checksum = ParkingStore.Hash(withoutRoot) }),
            Is.EqualTo((Guid.Empty, Guid.Empty)));
    }

    [Test]
    public void RepeatedStartAttemptsCannotExtendTheSixtySecondDeadline()
    {
        var gate = new RecoveryStartupGate();
        var start = TimeSpan.FromDays(3);
        for (var second = 0; second < 60; second++)
            Assert.That(gate.MayStart(false, start + TimeSpan.FromSeconds(second)), Is.False);
        Assert.That(gate.MayStart(false, start + TimeSpan.FromSeconds(60)), Is.True);
        Assert.That(gate.MayStart(false, start + TimeSpan.FromHours(7)), Is.True);
        gate.Reset();
        Assert.That(gate.MayStart(false, start + TimeSpan.FromHours(7)), Is.False);
        Assert.That(gate.MayStart(true, start + TimeSpan.FromHours(7)), Is.True);
    }

    [Test]
    public void SnapshotIndexFindsUppercaseJsonEscapedAndAdjacentIdentities()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var third = Guid.NewGuid();
        var snapshot = "{\"Grid\":\"identity: " + first.ToString().ToUpperInvariant() + "\\n" +
            second + third + "\"}";
        var identities = new HashSet<Guid>();
        RecoveryIdentityIndex.Collect(snapshot, identities);
        Assert.That(identities, Is.EquivalentTo(new[] { first, second, third }));
        RecoveryIdentityIndex.Collect(snapshot, identities);
        Assert.That(identities.Count, Is.EqualTo(3));
    }

    [Test]
    public async Task ApartmentAndParkingBulkIndexesMatchDurableMembershipWithoutPerAssetQueries()
    {
#if USE_SYSTEM_SQLITE
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#else
        SQLitePCL.Batteries_V2.Init();
#endif
        using var parking = new ParkingStore(":memory:");
        using var apartments = new ApartmentLayoutStore(":memory:");
        var user = Guid.NewGuid();
        var parkedItem = Guid.NewGuid(); var apartmentItem = Guid.NewGuid(); var looseItem = Guid.NewGuid();
        var purchase = parking.BeginPurchase(user, Guid.NewGuid(), 1);
        parking.GrantPurchase(user, purchase);
        var ship = new StoredShuttle(Guid.NewGuid(), "Recovered shuttle", "owner", 1, 200,
            "identity: " + parkedItem.ToString().ToUpperInvariant(), "");
        ship = ship with { Checksum = ParkingStore.Hash(ship.Grid) };
        parking.Save(user, purchase.Id, ship, null);
        parking.FinishSave(user, purchase.Id);
        apartments.SaveSnapshot(user, "home", new() { Grid = "identity: " + apartmentItem }, new() { Grid = "old" });
        var index = await parking.ReadRecoveryIdentitiesAsync();
        index.UnionWith(await apartments.ReadRecoveryIdentitiesAsync());
        foreach (var identity in new[] { parkedItem, apartmentItem, looseItem })
            Assert.That(index.Contains(identity), Is.EqualTo(parking.ContainsRecoveryIdentity(identity) || apartments.ContainsRecoveryIdentity(identity)));
        var names = await parking.ReadStoredShipNamesAsync();
        Assert.That(names[user], Is.EqualTo(new[] { ship.Name }));
        // A fresh pass must not retain an item removed by a later committed apartment snapshot.
        apartments.SaveSnapshot(user, "home", new() { Grid = "empty" }, new() { Grid = "empty" });
        Assert.That((await apartments.ReadRecoveryIdentitiesAsync()).Contains(apartmentItem), Is.False);
    }
}
