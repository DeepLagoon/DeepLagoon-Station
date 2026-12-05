using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.ShuttleParking;
using Microsoft.Data.Sqlite;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ParkingStoreReadTests
{
    [Test]
    public async Task BackgroundRedemptionKeepsOnePaymentOperationAndFinalPublicationFence()
    {
        using var store = new ParkingStore(":memory:");
        var owner = Guid.NewGuid();
        var purchase = store.BeginPurchase(owner, Guid.NewGuid(), 2);
        store.GrantPurchase(owner, purchase);
        var data = new string('я', 100000);
        var ship = new StoredShuttle(Guid.NewGuid(), "Stored", "Captain", 2, 12000, data,
            ParkingStore.Hash(data), UpgradesPreserved: true);
        store.Save(owner, purchase.Id, ship);
        store.FinishSave(owner, purchase.Id);
        var shift = Guid.NewGuid();
        var first = await store.BeginRedeemAsync(owner, purchase.Id, 2, shift, TimeSpan.Zero, true);
        var retry = await store.BeginRedeemAsync(owner, purchase.Id, 2, shift, TimeSpan.Zero, true);
        Assert.That(retry.Redemption, Is.EqualTo(first.Redemption).And.Not.EqualTo(Guid.Empty));
        Assert.That(retry.RedemptionPrice, Is.EqualTo(54000));
        Assert.That(retry.Ship, Is.EqualTo(ship));
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.BeginRedeemAsync(owner, purchase.Id, 3, shift, TimeSpan.Zero, true));
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.BeginRedeemAsync(owner, purchase.Id, 2, shift, TimeSpan.Zero, false));
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.BeginRedeemAsync(Guid.NewGuid(), purchase.Id, 2, shift, TimeSpan.Zero, true));
        Assert.Throws<InvalidOperationException>(() => store.CompleteRedeem(owner, purchase.Id));
        Assert.That(store.Slot(owner, purchase.Id).Ship, Is.EqualTo(ship));
        store.MarkPaid(owner, purchase.Id);
        store.CompleteRedeem(owner, purchase.Id);
        Assert.That(store.Slot(owner, purchase.Id).Ship, Is.Null);
        Assert.That(store.SlotSummaries(owner).Single().Phase, Is.EqualTo("empty"));
        Assert.Throws<InvalidOperationException>(() => store.CompleteRedeem(owner, purchase.Id));
    }

    [Test]
    public void SummaryReadsMeasureLargeSnapshotsWithoutMaterializingTheirGrid()
    {
        using var store = new ParkingStore(":memory:");
        var owner = Guid.NewGuid();
        var grid = new string('x', 2 * 1024 * 1024);
        for (var i = 0; i < 8; i++)
        {
            var purchase = store.BeginPurchase(owner, Guid.NewGuid(), 2);
            store.GrantPurchase(owner, purchase);
            store.Save(owner, purchase.Id, new StoredShuttle(Guid.NewGuid(), "Ship " + i, "Captain", 2,
                12000 + i, grid, ParkingStore.Hash(grid)));
            store.FinishSave(owner, purchase.Id);
        }
        var db = (SqliteConnection)typeof(ParkingStore).GetField("_db", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
        var expected = store.SlotSummaries(owner).ToArray();
        using var legacy = db.CreateCommand();
        legacy.CommandText = "SELECT id,category,json_remove(ship,'$.Grid'),phase,paid,preserve_upgrades,redemption_price FROM parking_slots WHERE owner=$owner ORDER BY category,rowid";
        legacy.Parameters.AddWithValue("$owner", owner.ToString());
        ParkingSlotSummary[] ReadLegacy()
        {
            using var reader = legacy.ExecuteReader();
            var result = new List<ParkingSlotSummary>();
            while (reader.Read()) result.Add(new(Guid.Parse(reader.GetString(0)), reader.GetInt32(1),
                reader.IsDBNull(2) ? null : JsonSerializer.Deserialize<StoredShuttleSummary>(reader.GetString(2)),
                reader.GetString(3), reader.GetInt64(4) != 0, reader.GetInt64(5) != 0, reader.GetInt64(6)));
            return result.ToArray();
        }
        Assert.That(ReadLegacy(), Is.EqualTo(expected));
        var samples = new List<object>();
        for (var round = 0; round < 6; round++)
        foreach (var cached in round % 2 == 0 ? new[] { false, true } : new[] { true, false })
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            for (var i = 0; i < 8; i++)
            {
                var result = cached ? store.SlotSummaries(owner).ToArray() : ReadLegacy();
                Assert.That(result, Is.EqualTo(expected));
            }
            samples.Add(new { round, cached, reads = 8, snapshotBytes = grid.Length * 8,
                elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated });
        }
        File.WriteAllText(Path.Combine(TestContext.CurrentContext.WorkDirectory, "parking-summary-samples.json"), JsonSerializer.Serialize(samples));
    }

    [Test]
    public void CachedSummaryDoesNotParseTheLargeSnapshotAndRollsBackWithIt()
    {
        using var store = new ParkingStore(":memory:");
        var owner = Guid.NewGuid();
        var purchase = store.BeginPurchase(owner, Guid.NewGuid(), 2);
        store.GrantPurchase(owner, purchase);
        var data = new string('я', 100000);
        var ship = new StoredShuttle(Guid.NewGuid(), "Original", "Captain", 2, 12000, data, ParkingStore.Hash(data));
        store.Save(owner, purchase.Id, ship);
        store.FinishSave(owner, purchase.Id);
        var db = (SqliteConnection)typeof(ParkingStore).GetField("_db", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
        using (var transaction = db.BeginTransaction())
        {
            using var update = db.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE parking_slots SET ship=json_set(ship,'$.Name','Changed') WHERE id=$id";
            update.Parameters.AddWithValue("$id", purchase.Id.ToString());
            update.ExecuteNonQuery();
            using var query = db.CreateCommand();
            query.Transaction = transaction;
            query.CommandText = "SELECT json_extract(summary,'$.Name') FROM parking_slots WHERE id=$id";
            query.Parameters.AddWithValue("$id", purchase.Id.ToString());
            Assert.That(query.ExecuteScalar(), Is.EqualTo("Changed"));
            transaction.Rollback();
        }
        Assert.That(store.Slot(owner, purchase.Id).Ship, Is.EqualTo(ship));
        // The list must use persisted small metadata. Disable parsing on this
        // connection so a regression cannot silently fall back to reading Grid.
        db.CreateFunction<string, string, string>("json_remove", (_, _) => throw new InvalidOperationException("Snapshot was parsed while reading a cached list."));
        var summaries = store.SlotSummaries(owner);
        Assert.That(summaries, Has.Count.EqualTo(1));
        Assert.That(summaries[0].Ship!.Name, Is.EqualTo("Original"));
        Assert.That(summaries[0].Ship.OriginalPrice, Is.EqualTo(12000));
    }

    [Test]
    public async Task LegacySummaryBackfillsWithoutChangingTheSavedShip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "parking-metadata-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "parking.db");
        var owner = Guid.NewGuid();
        var slot = Guid.NewGuid();
        const string data = "legacy snapshot";
        var ship = new StoredShuttle(Guid.NewGuid(), "Legacy", "Captain", 1, 15000, data, ParkingStore.Hash(data),
            SavedShift: Guid.NewGuid(), UpgradesPreserved: true, Vessel: "Test");
        try
        {
            using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = """
                    CREATE TABLE parking_slots(id TEXT PRIMARY KEY,owner TEXT NOT NULL,category INTEGER NOT NULL,
                        ship TEXT,phase TEXT NOT NULL DEFAULT 'empty',operation TEXT NOT NULL DEFAULT '',
                        character INTEGER NOT NULL DEFAULT -1,paid INTEGER NOT NULL DEFAULT 0);
                    INSERT INTO parking_slots(id,owner,category,ship,phase) VALUES($id,$owner,1,$ship,'stored');
                    """;
                command.Parameters.AddWithValue("$id", slot.ToString());
                command.Parameters.AddWithValue("$owner", owner.ToString());
                command.Parameters.AddWithValue("$ship", JsonSerializer.Serialize(ship));
                command.ExecuteNonQuery();
            }
            using var store = new ParkingStore(path);
            var ready = (Task)typeof(ParkingStore).GetProperty("SummaryBackfill", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
            await ready;
            Assert.That(store.SummaryBackfillError, Is.Null);
            Assert.That(store.Slot(owner, slot).Ship, Is.EqualTo(ship));
            var summary = store.SlotSummaries(owner).Single();
            Assert.That(summary.Ship!.Name, Is.EqualTo(ship.Name));
            Assert.That(summary.Ship.UpgradesPreserved, Is.True);
            using var check = new SqliteConnection($"Data Source={path};Pooling=False");
            check.Open();
            using var query = check.CreateCommand();
            query.CommandText = "SELECT summary FROM parking_slots WHERE id=$id";
            query.Parameters.AddWithValue("$id", slot.ToString());
            var json = (string)query.ExecuteScalar()!;
            Assert.That(json, Does.Not.Contain("\"Grid\""));
            Assert.That(JsonSerializer.Deserialize<StoredShuttleSummary>(json)!.Name, Is.EqualTo(ship.Name));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestCase(0)]
    [TestCase(4095)]
    [TestCase(4096)]
    [TestCase(100000)]
    public void StreamingChecksumMatchesExistingUtf8Snapshots(int prefix)
    {
        // Include a surrogate pair across a chunk boundary and invalid UTF-16.
        var text = new string('я', prefix) + "\U0001F680\ud800x\udc00\r\n" + new string('界', 9000);
        Assert.That(ParkingStore.Hash(text), Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))));
        Assert.That(ParkingStore.Hash(""), Is.EqualTo(Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()))));
    }

    [Test]
    public async Task MetadataAndBackgroundPreviewPreserveSnapshotAndOwnerChecks()
    {
        using var store = new ParkingStore(":memory:");
        var owner = Guid.NewGuid();
        var purchase = store.BeginPurchase(owner, Guid.NewGuid(), 2);
        store.GrantPurchase(owner, purchase);
        var data = new string('я', 100000);
        var ship = new StoredShuttle(Guid.NewGuid(), "Корабль", "Капитан", 2, 12000, data, ParkingStore.Hash(data),
            SavedShift: Guid.NewGuid(), FreeReturnAt: TimeSpan.FromMinutes(15), UpgradesPreserved: true);
        store.Save(owner, purchase.Id, ship);
        store.FinishSave(owner, purchase.Id);
        var summary = store.SlotSummaries(owner);
        Assert.That(summary, Has.Count.EqualTo(1));
        Assert.That(summary[0].Ship, Is.EqualTo(new StoredShuttleSummary(ship.Name, ship.OwnerName, ship.Category,
            ship.OriginalPrice, ship.SavedShift, ship.FreeReturnAt, ship.UpgradesPreserved)));
        Assert.That(store.SlotSummaries(Guid.NewGuid()), Is.Empty);
        Assert.That(store.CanPreview(Guid.NewGuid(), purchase.Id), Is.False);
        Assert.Throws<InvalidOperationException>(() => store.Slot(Guid.NewGuid(), purchase.Id));
        Assert.That((await store.ReadPreviewAsync(owner, purchase.Id)).Ship, Is.EqualTo(ship));
        Assert.That(await store.IsPreviewCurrentAsync(owner, purchase.Id, ship.Checksum), Is.True);
        Assert.That(await store.IsPreviewCurrentAsync(owner, purchase.Id, "changed"), Is.False);
        Assert.That(await store.IsPreviewCurrentAsync(Guid.NewGuid(), purchase.Id, ship.Checksum), Is.False);
    }

    [Test]
    public void SingleSlotReadDoesNotDeserializeOtherShips()
    {
        var directory = Path.Combine(Path.GetTempPath(), "parking-read-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "parking.db");
        try
        {
            using var store = new ParkingStore(path);
            var owner = Guid.NewGuid();
            var a = store.BeginPurchase(owner, Guid.NewGuid(), 1);
            store.GrantPurchase(owner, a);
            var b = store.BeginPurchase(owner, Guid.NewGuid(), 1);
            store.GrantPurchase(owner, b);
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                // Valid JSON passes SQLite's expression index, but cannot be
                // deserialized as a shuttle. Reading A must never materialize B.
                command.CommandText = """UPDATE parking_slots SET ship='{"Identity":"invalid-guid"}' WHERE id=$id""";
                command.Parameters.AddWithValue("$id", b.Id.ToString());
                command.ExecuteNonQuery();
            }
            Assert.That(store.Slot(owner, a.Id).Ship, Is.Null);
            Assert.Throws<InvalidOperationException>(() => store.Slot(Guid.NewGuid(), a.Id));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
