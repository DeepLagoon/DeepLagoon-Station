using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Reconstruction;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Administration.Logs;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using EntityUid = Robust.Shared.GameObjects.EntityUid;

namespace Content.Tests.Server;

[TestFixture, NonParallelizable]
public sealed class ReconstructionArchiveTests
{
    private const long Epoch = 1_800_000_000_000;
    private DirectoryInfo _directory = null!;
    private string Root => _directory.FullName;
    private TraceArchive Open(long limit = 50_000_000_000L) => new(Root, limit, reserveCheck: () => true);

    [SetUp]
    public void SetUp()
    {
#if USE_SYSTEM_SQLITE
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#else
        SQLitePCL.Batteries_V2.Init();
#endif
        _directory = Directory.CreateTempSubdirectory("DL-reconstruction-tests-");
    }

    [TearDown]
    public void TearDown()
    {
        if (_directory != null && _directory.Exists)
            _directory.Delete(recursive: true);
    }

    private static void Write(TraceArchive archive, int round, params TraceFact[] rows)
    {
        foreach (var row in rows)
            Assert.That(archive.TryWrite(round, row), Is.True);
        archive.Flush();
    }

    private static async Task Until(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(15))
                Assert.Fail("Timed out waiting for the archive worker.");
            await Task.Delay(20);
        }
    }

    [Test]
    public async Task ItemReviewSeparatesInstancesAndReturnsOnlyConfirmedHistory()
    {
        const int round = 208;
        ItemLogResult Read(ItemLogRequest query)
        {
            query.Round = round;
            return ItemLogReader.Read(Root, query, default)!;
        }

        Assert.That(ItemLogReader.Read(Root, new() { Round = round }, default), Is.Null);
        await using (var archive = Open())
        {
            Write(archive, round,
                new(Epoch, 1, TraceKind.Grid, Subject: 99, Map: 1, Count: (int)TraceShape.Grid, Detail: "Орион"),
                new(Epoch, 1, TraceKind.Spawn, Subject: 5, Target: 99, Map: 1, Count: (int)TraceShape.Person, Detail: "Иван"),
                new(Epoch, 1, TraceKind.Attach, Subject: 5, Detail: "Pilot", User: Guid.NewGuid()),
                new(Epoch, 1, TraceKind.Spawn, Subject: 6, Count: (int)TraceShape.Item, Detail: "Рюкзак"),
                new(Epoch, 1, TraceKind.Insert, Subject: 6, Target: 5, Detail: "back"),
                new(Epoch, 1, TraceKind.Spawn, Subject: 7, Count: (int)TraceShape.Item, Detail: "Лазерный меч") { Prototype = "EnergySword" },
                new(Epoch, 1, TraceKind.Spawn, Subject: 8, Count: (int)TraceShape.Item, Detail: "Лазерный меч") { Prototype = "EnergySword" },
                new(Epoch, 1, TraceKind.Checkpoint));
            Write(archive, round,
                new(Epoch + 1, 2, TraceKind.Relocate, Subject: 8, Target: 99, Map: 1, X: 2, Y: 3),
                new(Epoch + 1, 2, TraceKind.Insert, Subject: 7, Target: 6, Detail: "storage", Map: 1, X: -7.25f, Y: 13),
                new(Epoch + 2, 3, TraceKind.Transfer, Actor: 5, Subject: 7, Target: 6),
                new(Epoch + 3, 4, TraceKind.Chat, Actor: 5, Subject: 7, Detail: "СЕКРЕТ"),
                new(Epoch + 4, 5, TraceKind.Document, Actor: 5, Subject: 7, Detail: "СЕКРЕТ"),
                new(Epoch + 5, 6, TraceKind.Action, Actor: 5, Subject: 7, Detail: "СЕКРЕТ"),
                new(Epoch + 6, 7, TraceKind.Remove, Subject: 7, Target: 6, Detail: "storage"),
                new(Epoch + 7, 8, TraceKind.Gap),
                new(Epoch + 8, 9, TraceKind.Resume));
        }

        Assert.That(Read(new() { Search = "ЗЕРНЫЙ МЕ" }).Rows.Select(x => x.Entity), Is.EqualTo(new[] { 8, 7 }));
        Assert.That(Read(new() { Search = "GYSwoRd" }).Rows.Length, Is.EqualTo(2));
        Assert.That(Read(new() { Search = "#7" }).Rows.Single().Entity, Is.EqualTo(7));
        Assert.That(Read(new() { View = ItemLogView.Holders, Search = "pILOT" }).Rows.Single().Entity, Is.EqualTo(5));
        var position = Read(new() { View = ItemLogView.History, Entity = 8, At = Epoch + 1 }).Rows.First();
        Assert.That(position.Text, Does.Contain("на гриде #99 (2, 3)").And.Not.Contain("карта 1"));
        var filtered = Read(new() { Search = "меч", Player = "pilot", Container = "рюк", Ship = "#99", At = Epoch + 2 });
        Assert.That(filtered.Rows.Single().Entity, Is.EqualTo(7));
        var inventory = new ItemLogRequest { View = ItemLogView.Inventory, Entity = 5, At = Epoch + 2 };
        Assert.That(Read(inventory).Rows.Select(x => x.Entity), Is.EqualTo(new[] { 6, 7 }));
        inventory.At = Epoch + 6;
        Assert.That(Read(inventory).Rows.Single().Entity, Is.EqualTo(6));
        inventory.At++;
        Assert.That(Read(inventory).Status, Does.Contain("Пробел"));
        inventory.At++;
        Assert.That(Read(inventory).Rows, Is.Empty);

        var history = new ItemLogRequest { View = ItemLogView.History, Entity = 7, At = Epoch + 6, From = Epoch + 1 };
        var rows = Read(history).Rows;
        Assert.That(rows, Has.Length.EqualTo(3));
        Assert.That(rows.Select(x => x.At), Is.Ordered.Descending);
        Assert.That(rows.Last().Text, Does.Contain("Рюкзак #6 → Иван #5 → Орион #99").And.Contain("(-7.25, 13)"));
        Assert.That(rows.Any(x => x.Text.Contains("СЕКРЕТ")), Is.False);
        history.Player = "PILOT";
        history.Container = "#6";
        history.Ship = "ори";
        Assert.That(Read(history).Rows.Length, Is.EqualTo(3));
        history.Ship = "Другой";
        Assert.That(Read(history).Rows, Is.Empty);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ItemLogReader.Read(Root, inventory, cts.Token));
    }

    [Test]
    public async Task ItemSearchPagesAndPrePrototypeArchivesRemainReadable()
    {
        await using (var archive = Open())
        {
            for (var i = 1; i <= 63; i++)
                archive.TryWrite(77, new(Epoch, 1, TraceKind.Spawn, Subject: i, Count: (int)TraceShape.Item, Detail: "Гайка"));
        }
        var q = new ItemLogRequest { Round = 77, Search = "гайка" };
        var first = ItemLogReader.Read(Root, q, default)!;
        Assert.That(first.More, Is.True);
        Assert.That(first.Rows.Length, Is.EqualTo(ItemLogReader.PageSize));
        q.Offset = ItemLogReader.PageSize;
        var last = ItemLogReader.Read(Root, q, default)!;
        Assert.That(last.More, Is.False);
        Assert.That(first.Rows.Concat(last.Rows).Select(x => x.Entity).Distinct().Count(), Is.EqualTo(63));
        using (var db = TraceArchive.Open(TraceArchive.FileName(Root, 77), true))
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "ALTER TABLE names DROP COLUMN prototype; ALTER TABLE names DROP COLUMN shape;";
            cmd.ExecuteNonQuery();
        }
        var legacy = ItemLogReader.Read(Root, q, default)!;
        Assert.That(legacy.Rows.Length, Is.EqualTo(13));
        Assert.That(legacy.Status, Does.Contain("без прототипов"));
        var old = new TraceReader(Root).Read(new TraceRequest(TraceAction.Follow) { Round = 77, Selected = 1 });
        Assert.That(old.Prototypes, Is.Empty);
    }

    [Test]
    public async Task VitalsFollowDamageHealingThresholdsAndSeeksWithoutGuessingOldHp()
    {
        var crit = new TraceVitals(12034, 12000, Content.Shared.Mobs.MobState.Critical);
        var healed = new TraceVitals(6551, 13500, Content.Shared.Mobs.MobState.Alive);
        var spawn = new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 7, Map: 1, Count: (int)TraceShape.Person);
        var health = TraceFact.Health(Epoch + 500, 2, 7, crit);
        Assert.That((health.TargetEntity, health.SourceEntity), Is.EqualTo((0, 0)));
        await using (var archive = Open())
        {
            Write(archive, 92, spawn, new(Epoch, 1, TraceKind.Checkpoint), health,
                TraceFact.Health(Epoch + 600, 3, 7, healed), new(Epoch + 800, 4, TraceKind.End, Subject: 7));
        }
        var reader = new TraceReader(Root);
        TraceFrame At(int ms) => reader.Read(new TraceRequest(TraceAction.Seek) { Round = 92, Selected = 7, At = Epoch + ms });
        Assert.That(At(0).Vitals, Is.Empty);
        Assert.That(At(500).Vitals[7].Remaining, Is.Zero);
        Assert.That(At(600).Vitals[7].Remaining, Is.EqualTo(6949));
        Assert.That(At(600).Scene.Any(r => r.Kind == TraceKind.Vitals), Is.False);
        Assert.That(At(800).Vitals, Is.Empty);
        Assert.That(At(550).Vitals[7], Is.EqualTo(crit));
        Assert.That(At(499).Vitals, Is.Empty);

        var world = new TraceWorld();
        world.Apply(spawn);
        world.Apply(health);
        var restored = new TraceWorld();
        foreach (var fact in TraceCodec.Decode(TraceCodec.Encode(world.Snapshot(Epoch + 500), Epoch)))
            restored.Apply(fact);
        Assert.That(restored.TryVitals(7, out var saved), Is.True);
        Assert.That(saved.Vitals, Is.EqualTo(crit));
        restored.Apply(new(Epoch + 550, 3, TraceKind.Gap));
        Assert.That(restored.TryVitals(7, out _), Is.False);
    }

    [Test]
    public async Task NearbyImpactKeepsTheOffscreenShotAndItsWeaponThroughDenseTraffic()
    {
        await using (var archive = Open())
        {
            Write(archive, 93,
                new(Epoch, 1, TraceKind.Spawn, Subject: 7, Map: 1, X: 40, Count: (int)TraceShape.Person, Detail: "Стрелок"),
                new(Epoch, 1, TraceKind.Spawn, Subject: 8, Map: 1, Count: (int)TraceShape.Person, Detail: "Цель"),
                new(Epoch, 1, TraceKind.Spawn, Subject: 9, Map: 1, X: 40, Count: (int)TraceShape.Item, Detail: "Оружие"),
                new(Epoch, 1, TraceKind.Checkpoint),
                new(Epoch, 1, TraceKind.Shot, Actor: 7, Subject: 9, Target: 81, Map: 1, X: 40, Link: 12),
                new(Epoch + 200, 2, TraceKind.Damage, Actor: 7, Subject: 10, Target: 8, Source: 9, Map: 1, Link: 12, Value: 7.91f),
                new(Epoch + 250, 2, TraceKind.End, Subject: 9));
            Write(archive, 93, Enumerable.Range(0, 520).Select(i =>
                new TraceFact(Epoch + 500, 3, TraceKind.Action, Subject: 8, Map: 1)).ToArray());
        }
        var reader = new TraceReader(Root);
        var frame = reader.Read(new TraceRequest(TraceAction.Search) { Round = 93, Selected = 8, Query = "Цель" });
        Assert.That(frame.Truncated, Is.True);
        Assert.That(frame.Scene.Single(r => r.Kind == TraceKind.Shot).Subject, Is.EqualTo(9));
        Assert.That(frame.CombatNames[9], Is.EqualTo("Оружие"));
        Assert.That(frame.CombatNames[7], Is.EqualTo("Стрелок"));
        Assert.That(frame.Damage[frame.Scene.Single(r => r.Kind == TraceKind.Damage)], Is.EqualTo(7.91f));
        Assert.That(frame.Vitals, Is.Empty);
    }

    [Test]
    public async Task PlaybackTracksOwnersAcrossMapsAndKeepsHistoricalSlotsSeparateFromSearch()
    {
        await using (var archive = Open())
        {
            Write(archive, 91,
                new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 7, Map: 1, X: 2, Count: (int)TraceShape.Person, Detail: "Свидетель") { Prototype = "MobHuman" },
                new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 8, Map: 1, Count: (int)TraceShape.Item, Detail: "Рюкзак") { Prototype = "ClothingBackpack" },
                new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 9, Map: 1, Count: (int)TraceShape.Item, Detail: "Ручка") { Prototype = "Pen" },
                new(Epoch, 1, TraceKind.Insert, Subject: 8, Target: 7, Detail: "back"),
                new(Epoch, 1, TraceKind.Insert, Subject: 9, Target: 8, Detail: "bag"),
                new(Epoch, 1, TraceKind.Insert, Subject: 10, Target: 7, Detail: "body_root_part"),
                new(Epoch, 1, TraceKind.Checkpoint),
                new(Epoch + 500, 2, TraceKind.Chat, Actor: 7, Map: 1, X: 2, Detail: "Речь · Свидетель · Проверка"),
                new(Epoch + 1000, 3, TraceKind.Move, Subject: 7, Map: 2, X: 150, Y: 16),
                new(Epoch + 1200, 4, TraceKind.Insert, Subject: 9, Target: 7, Detail: "body_part_slot_left hand"),
                new(Epoch + 1600, 5, TraceKind.Remove, Subject: 9, Target: 7),
                new(Epoch + 1600, 5, TraceKind.Drop, Actor: 7, Subject: 9, Map: 2, X: 150, Y: 16));
        }
        var reader = new TraceReader(Root);
        var frame = reader.Read(new TraceRequest(TraceAction.Search) { Round = 91, At = Epoch + 500, Selected = 7, Query = "Рюкзак" });
        Assert.That(frame.Events.Single().Subject, Is.EqualTo(8));
        Assert.That(frame.Scene.Any(r => r.Kind == TraceKind.Chat), Is.True);
        Assert.That(frame.Slots.Select(s => (s.Id, s.Parent, s.Slot)), Is.EqualTo(new[] { (8, 7, "back"), (9, 8, "bag") }));
        Assert.That(frame.Prototypes[7], Is.EqualTo("MobHuman"));
        Assert.That(frame.Prototypes[8], Is.EqualTo("ClothingBackpack"));
        var request = new TraceRequest(TraceAction.Advance) { Round = 91, Selected = 9, Map = 1, At = Epoch + 1000 };
        var moved = reader.Read(request);
        Assert.That((moved.Focus, moved.Map, moved.X, moved.Y), Is.EqualTo((7, 2, 150f, 16f)));
        request.Selected = 7;
        request.At += 200;
        var hand = reader.Read(request);
        Assert.That(hand.Slots.Single(s => s.Id == 9).Parent, Is.EqualTo(7));
        request.Map = 2;
        request.Action = TraceAction.Pan;
        request.Inspecting = true;
        request.X = 130; request.Y = 16;
        var away = reader.Read(request);
        Assert.That(away.Inspecting, Is.True);
        Assert.That(away.X, Is.EqualTo(130));
        request.X = 149;
        var back = reader.Read(request);
        Assert.That(back.Inspecting, Is.False);
        Assert.That(back.X, Is.EqualTo(150));
        var end = reader.Read(new TraceRequest(TraceAction.Seek) { Round = 91, Selected = 7 });
        Assert.That(end.At, Is.EqualTo(Epoch + 1600));
        Assert.That(end.Slots.Select(s => s.Id), Is.EqualTo(new[] { 8 }));
        Assert.That(end.Prototypes[9], Is.EqualTo("Pen"));
    }

    [Test]
    public async Task RegionAndOperationHistoryNeverMixMapsLocalCoordinatesOrFutureEvents()
    {
        await using (var archive = Open())
        {
            Write(archive, 108,
                new(Epoch, 1, TraceKind.Grid, Subject: 99, Map: 1, X: 500),
                new(Epoch, 1, TraceKind.Spawn, Subject: 10, Target: 99, Map: 1, X: -3),
                new(Epoch, 1, TraceKind.Checkpoint),
                new(Epoch + 1, 2, TraceKind.Relocate, Subject: 10, Target: 99, Map: 1, X: -2),
                new(Epoch + 2, 3, TraceKind.ShotAttempt, Subject: 12, Map: 1, X: -3, Link: 54),
                new(Epoch + 3, 4, TraceKind.Shot, Subject: 14, Map: 1, X: -5, Link: 55, Related: 54),
                new(Epoch + 4, 5, TraceKind.Impact, Subject: 16, Map: 1, X: 120, Link: 55),
                new(Epoch + 5, 6, TraceKind.Chat, Actor: 18, Map: 2, X: -2),
                new(Epoch + 6, 7, TraceKind.Chat, Actor: 19, Map: 1, X: -26),
                new(Epoch + 7, 8, TraceKind.Chat, Actor: 20, Map: 1, X: -2));
        }
        var reader = new TraceReader(Root);
        var region = reader.Read(new TraceRequest(TraceAction.Area)
            { Round = 108, Map = 1, X = -1, Radius = 4, At = Epoch + 6 });
        Assert.That(region.Events.Select(x => x.Kind), Is.EqualTo(new[] { TraceKind.Shot, TraceKind.ShotAttempt }));
        foreach (var link in new long[] { 54, 55 })
        {
            var chain = reader.Read(new TraceRequest(TraceAction.Chain) { Round = 108, Link = link });
            Assert.That(chain.Events, Has.Length.EqualTo(2));
            Assert.That(chain.Events.All(x => x.Link == link || x.Related == link), Is.True);
        }
    }

    [Test]
    public async Task CannotPublishASnapshotDuringInitialScanOrAfterARecorderGap()
    {
        await using (var archive = Open())
        {
            Write(archive, 109, new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 1, Count: 1));
            Write(archive, 109, new TraceFact(Epoch + 1800001, 2, TraceKind.Stack, Subject: 3, Count: 4));
            Write(archive, 109, new TraceFact(Epoch + 1850000, 3, TraceKind.Chat, Actor: 1, Map: 1),
                new(Epoch + 1860000, 4, TraceKind.Checkpoint),
                new(Epoch + 1864000, 5, TraceKind.Gap),
                new(Epoch + 1866000, 6, TraceKind.Resume),
                new(Epoch + 1869000, 7, TraceKind.Checkpoint));
        }
        var reader = new TraceReader(Root);
        foreach (var time in new[] { 1850000, 1864500, 1867500 })
        {
            var request = new TraceRequest(TraceAction.Preview)
                { Round = 109, Map = 1, At = Epoch + time, Radius = 4, Seconds = 1 };
            Assert.Throws<InvalidDataException>(() => reader.Prepare(request));
        }
    }

    [Test]
    public void CodecPreservesSparseAndFullRowsIncludingNegativeOffsets()
    {
        var rows = new[]
        {
            new TraceFact(Epoch - 500, uint.MaxValue, TraceKind.Spawn, Subject: 7),
            new TraceFact(Epoch, 0, TraceKind.Chat, 3, 5, 20, 1, 2, -18.25f, 90, 11, -42, -4, 0.125f,
                long.MaxValue, 32, "Станок Ω\n<бумага> 🛠", Guid.NewGuid()),
            new TraceFact(Epoch + 50000, 2, TraceKind.Ammo, Detail: ""),
        };
        var bytes = TraceCodec.Encode(rows, Epoch);
        Assert.That(TraceCodec.Decode(bytes), Is.EqualTo(rows));
        Assert.That(TraceCodec.Decode(TraceCodec.Encode(Array.Empty<TraceFact>(), Epoch)), Is.Empty);
    }

    [Test]
    public void OccupantsRemainVisibleInsideMovingContainers()
    {
        var world = new TraceWorld();
        world.Apply(new(Epoch, 1, TraceKind.Spawn, Subject: 7, Map: 1, X: 60, Count: (int)TraceShape.Person));
        world.Apply(new(Epoch, 1, TraceKind.Spawn, Subject: 9, Map: 2, X: 180, Count: (int)TraceShape.Equipment));
        world.Apply(new(Epoch, 2, TraceKind.Insert, Subject: 7, Target: 9));
        var inside = world.Area(2, new(180, 0), 5).Single(m => m.Id == 7);
        Assert.That((inside.X, inside.Parent), Is.EqualTo((180f, 9)));
        Assert.That(world.Area(1, new(60, 0), 5), Is.Empty);
        world.Apply(new(Epoch, 3, TraceKind.Remove, Subject: 7, Target: 9));
        Assert.That(world.Area(2, new(180, 0), 5).Any(m => m.Id == 7), Is.False);
    }

    [Test]
    public void NestedInventoryFollowsTurningGridAndSurvivesCheckpoint()
    {
        var world = new TraceWorld();
        var user = Guid.NewGuid();
        world.Apply(new(Epoch, 1, TraceKind.Grid, Subject: 10, Map: 9, X: 100, Y: 200, Value: MathF.PI / 2));
        world.Apply(new(Epoch, 1, TraceKind.Floor, Subject: 10, X: 2, Y: 3, Count: 1));
        world.Apply(new(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 9, Target: 10, X: 2, Y: 3,
            Count: (int)TraceShape.Person, Detail: "Игрок"));
        world.Apply(new(Epoch, 1, TraceKind.Attach, Subject: 1, User: user));
        world.Apply(new(Epoch, 2, TraceKind.Spawn, Subject: 2, Map: 9, Count: (int)TraceShape.Item));
        world.Apply(new(Epoch, 2, TraceKind.Spawn, Subject: 3, Map: 9, Count: (int)TraceShape.Item));
        world.Apply(new(Epoch, 2, TraceKind.Insert, Subject: 2, Target: 1, Detail: "back"));
        world.Apply(new(Epoch, 2, TraceKind.Insert, Subject: 3, Target: 2, Detail: "bag"));
        world.Apply(new(Epoch, 2, TraceKind.Stack, Subject: 3, Count: 31));
        world.Apply(new(Epoch, 2, TraceKind.Ammo, Subject: 3, Count: 7));
        Assert.That(world.Resolve(3).Pos, Is.EqualTo(new Vector2(97, 202)));
        var restored = new TraceWorld();
        foreach (var row in TraceCodec.Decode(TraceCodec.Encode(world.Snapshot(Epoch + 50), Epoch + 50)))
            restored.Apply(row);
        Assert.That(restored.Player(user), Is.EqualTo(1));
        Assert.That(restored.Root(3), Is.EqualTo(1));
        Assert.That(restored.Slot(2), Is.EqualTo("back"));
        Assert.That(restored.Amount(3), Is.EqualTo(31));
        Assert.That(restored.Ammo(3), Is.EqualTo(7));
        var markers = restored.Area(9, new Vector2(97, 202), 5).ToArray();
        Assert.That(markers.Any(m => m.Shape == TraceShape.Floor), Is.True);
        Assert.That(markers.Any(m => m.Id is 2 or 3), Is.False);
        restored.Apply(new(Epoch + 100, 4, TraceKind.Grid, Subject: 10, Map: 11, X: 7, Y: 8));
        Assert.That(restored.Resolve(3), Is.EqualTo((11, new Vector2(9, 11))));
        restored.Apply(new(Epoch + 100, 5, TraceKind.Insert, Subject: 3, Target: 1, Detail: "left"));
        restored.Apply(new(Epoch + 100, 5, TraceKind.Remove, Subject: 3, Target: 2));
        Assert.That(restored.Owner(3), Is.EqualTo(1));
        Assert.That(restored.Children(2), Is.Empty);
        restored.Apply(new(Epoch + 200, 6, TraceKind.End, Subject: 3));
        Assert.That(restored.Has(3), Is.False);
        Assert.That(restored.Amount(3), Is.EqualTo(-1));
        Assert.That(restored.Ammo(3), Is.EqualTo(-1));
    }

    [Test]
    public async Task ReaderSeeksAcrossCheckpointsFindsAccountsAndFollowsStorageAliases()
    {
        var user = Guid.NewGuid();
        await using (var archive = Open())
        {
            Write(archive, 24,
                new(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 4, Count: (int)TraceShape.Person, Detail: "Космонавт"),
                new(Epoch, 1, TraceKind.Attach, Subject: 1, User: user, Detail: "AccountName"),
                new(Epoch + 1, 2, TraceKind.Spawn, Subject: 2, Map: 4, Count: (int)TraceShape.Item, Detail: "Рюкзак"),
                new(Epoch + 2, 3, TraceKind.Insert, Subject: 2, Target: 1, Detail: "back"),
                new(Epoch + 3, 4, TraceKind.Spawn, Subject: 3, Map: 4, Count: (int)TraceShape.Item, Detail: "Ручка"),
                new(Epoch + 4, 5, TraceKind.Insert, Subject: 3, Target: 2, Detail: "bag"),
                new(Epoch + 5, 6, TraceKind.Move, Subject: 1, Map: 4, X: 12, Y: 21),
                new(Epoch + 6, 7, TraceKind.Checkpoint));
            Write(archive, 24,
                new(Epoch + 1_900_000, 10, TraceKind.Store, Actor: 1, Subject: 3, Link: 21),
                new(Epoch + 1_900_001, 11, TraceKind.End, Subject: 3),
                new(Epoch + 1_900_002, 12, TraceKind.Spawn, Subject: 6, Map: 4, Count: (int)TraceShape.Item, Detail: "Ручка"),
                new(Epoch + 1_900_003, 13, TraceKind.Alias, Subject: 6, Target: 3, Link: 21),
                new(Epoch + 1_900_004, 14, TraceKind.Insert, Subject: 6, Target: 2, Detail: "bag"));
            Write(archive, 24, new TraceFact(Epoch + 2_000_000, 20, TraceKind.Move, Subject: 1, Map: 4, X: 33, Y: 22));
        }
        var reader = new TraceReader(Root);
        var frame = reader.Read(new TraceRequest(TraceAction.Follow) { Round = 24 }, user);
        Assert.That(frame.Selected, Is.EqualTo(1));
        Assert.That(frame.InventoryIds, Is.EqualTo(new[] { 2, 6 }));
        Assert.That(frame.X, Is.EqualTo(33));
        var previous = reader.Read(new TraceRequest(TraceAction.Follow) { Round = 24, At = Epoch + 6, Selected = 1 });
        Assert.That(previous.InventoryIds, Is.EqualTo(new[] { 2, 3 }));
        Assert.That(previous.X, Is.EqualTo(12));
        var search = reader.Read(new TraceRequest(TraceAction.Search) { Round = 24, Query = "РУЧКА" });
        Assert.That(search.Events.Select(e => e.Subject), Is.EquivalentTo(new[] { 3, 6 }));
        Assert.That(reader.Read(new TraceRequest(TraceAction.Search) { Round = 24, Query = "accountname" })
            .Events.Single().Subject, Is.EqualTo(1));
        Assert.That(reader.Read(new TraceRequest(TraceAction.Search) { Round = 24, Query = "#6" })
            .Events.Single().Subject, Is.EqualTo(6));
        var history = reader.Read(new TraceRequest(TraceAction.History) { Round = 24, Selected = 6 });
        Assert.That(history.Events.Any(e => e.Kind == TraceKind.Store && e.Subject == 3), Is.True);
        Assert.That(history.Events.Any(e => e.Kind == TraceKind.Insert && e.Subject == 6), Is.True);
    }

    [Test]
    public async Task LiveReaderAcceptsNextPageAtTheSameTickWithoutReplayingPreviousPage()
    {
        await using var archive = Open();
        Write(archive, 6,
            new(Epoch, 42, TraceKind.Spawn, Subject: 5, Map: 1, X: 1, Detail: "Сейф"),
            new(Epoch, 42, TraceKind.Action, Subject: 5, Map: 1, Link: 20));
        await Until(() => archive.Written == 2);
        var reader = new TraceReader(Root);
        var seek = new TraceRequest(TraceAction.Follow) { Round = 6, Selected = 5 };
        Assert.That(reader.Read(seek).X, Is.EqualTo(1));
        Write(archive, 6,
            new(Epoch, 42, TraceKind.Move, Subject: 5, Map: 1, X: 2),
            new(Epoch, 42, TraceKind.Action, Subject: 5, Map: 1, Link: 21));
        await Until(() => archive.Written == 4);
        Assert.That(reader.Read(seek).X, Is.EqualTo(2));
        Assert.That(reader.Read(seek).Events.Where(r => r.Kind == TraceKind.Action).Select(r => r.Link),
            Is.EqualTo(new long[] { 21, 20 }));
    }

    [Test]
    public async Task DenseWindowCompactsInOrderAndExpiresBeforePreview()
    {
        await using (var a = Open())
        {
            Write(a, 6, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
            Write(a, 6, Enumerable.Range(1, 33000)
                .Select(i => new TraceFact(Epoch + 1, 2, TraceKind.Action, Subject: 1, Map: 1, Link: i)).ToArray());
            Write(a, 6, new TraceFact(Epoch + 12_000, 3, TraceKind.Action, Subject: 2, Map: 1, Link: 33001));
        }
        var reader = new TraceReader(Root);
        var dense = reader.Read(new TraceRequest(TraceAction.Seek) { Round = 6, Map = 1, At = Epoch + 1 });
        Assert.That(dense.Truncated, Is.True);
        Assert.That(dense.Events.Take(3).Select(e => e.Link), Is.EqualTo(new long[] { 33000, 32999, 32998 }));
        var preview = reader.Prepare(new TraceRequest(TraceAction.Preview)
            { Round = 6, Map = 1, At = Epoch + 12_000, Radius = 10, Seconds = 1 });
        Assert.That(preview.Frames.Single().Events.Single().Link, Is.EqualTo(33001));
    }

    [Test]
    public async Task ManyActionsOnOneTickPageWithoutDuplicates()
    {
        await using (var archive = Open())
        {
            Write(archive, 10, Enumerable.Range(1, 217)
                .Select(i => new TraceFact(Epoch, 1, TraceKind.Action, Subject: 1, Link: i)).ToArray());
        }
        var reader = new TraceReader(Root);
        var links = new List<long>();
        foreach (var action in new[] { TraceAction.History, TraceAction.More, TraceAction.More, TraceAction.More })
            links.AddRange(reader.Read(new TraceRequest(action) { Round = 10, Selected = 1 }).Events.Select(e => e.Link));
        Assert.That(links, Is.EqualTo(Enumerable.Range(1, 217).Reverse().Select(i => (long)i)));
    }

    [Test]
    public async Task HistoryDistinguishesLocationAndDoorStateFromEntityReferences()
    {
        await using (var archive = Open())
        {
            Write(archive, 10,
                new(Epoch, 1, TraceKind.Action, Actor: 1, Subject: 2),
                new(Epoch, 1, TraceKind.Spawn, Subject: 8, Map: 5, Target: 1, Source: 2, Count: (int)TraceShape.Door),
                new(Epoch, 1, TraceKind.Relocate, Subject: 9, Map: 5, Target: 1));
        }
        var reader = new TraceReader(Root);
        foreach (var id in new[] { 1, 2 })
        {
            var history = reader.Read(new TraceRequest(TraceAction.History) { Round = 10, Selected = id });
            Assert.That(history.Events.Select(e => e.Kind), Is.EqualTo(new[] { TraceKind.Action }));
        }
    }

    [Test]
    public async Task OversizeDocumentAtHeadOfPageStillHonorsTextLimitAndResumePosition()
    {
        await using (var archive = Open())
        {
            Write(archive, 10,
                new(Epoch, 1, TraceKind.Action, Actor: 1, Subject: 8),
                new(Epoch, 1, TraceKind.Document, Subject: 8, Detail: new string('я', 65000)));
        }
        var reader = new TraceReader(Root);
        var head = reader.Read(new TraceRequest(TraceAction.History) { Round = 10, Selected = 8 });
        Assert.That(head.Events.Single().Text.Length, Is.LessThanOrEqualTo(48001));
        var rest = reader.Read(new TraceRequest(TraceAction.More) { Round = 10, Selected = 8 });
        Assert.That(rest.Events.Single().Kind, Is.EqualTo(TraceKind.Action));
    }

    [Test]
    public async Task HistoryResumesAtLastVisibleRowWhenLongDocumentsHitTextBudget()
    {
        await using (var archive = Open())
        {
            Write(archive, 10, Enumerable.Range(1, 7)
                .Select(i => new TraceFact(Epoch, 1, TraceKind.Document, Subject: 8, Link: i,
                    Detail: new string('я', 26000))).ToArray());
        }
        var reader = new TraceReader(Root);
        var links = new List<long>();
        for (var page = 0; page < 8; page++)
        {
            var request = new TraceRequest(page == 0 ? TraceAction.History : TraceAction.More) { Round = 10, Selected = 8 };
            var rows = reader.Read(request).Events;
            if (rows.Length == 0) break;
            links.AddRange(rows.Select(r => r.Link));
        }
        Assert.That(links, Is.EqualTo(new long[] { 7, 6, 5, 4, 3, 2, 1 }));
    }

    private async Task Seed(string path, int round)
    {
        await using var a = new TraceArchive(path, capacity: 4, reserveCheck: () => true);
        Write(a, round,
            new(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 1, Count: (int)TraceShape.Person, Detail: $"Игрок {round}"),
            new(Epoch, 1, TraceKind.Spawn, Subject: 2, Map: 1, Count: (int)TraceShape.Item, Detail: "Вещь"),
            new(Epoch, 1, TraceKind.Insert, Subject: 2, Target: 1, Detail: "belt"),
            new(Epoch, 1, TraceKind.Checkpoint),
            new(Epoch + 1, 2, TraceKind.Move, Subject: 1, Map: 1, X: 4),
            new(Epoch + 2, 3, TraceKind.Chat, Actor: 1, Map: 1, Detail: "Сообщение"));
        await Until(() => a.Written == 6);
    }

    [Test]
    public void ObservedShapesPreserveDenseAndSparseIdsThroughChangesAndClear()
    {
        var shapes = Enum.GetValues<TraceShape>();
        var index = new TraceShapes();
        const int count = 2_000_000;
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 1; i <= count; i++)
            if (!index.Set(new EntityUid(i), shapes[i % shapes.Length]))
                Assert.Fail($"Unexpected duplicate {i}");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(index.Count, Is.EqualTo(count));
        for (var i = 1; i <= count; i++)
            if (!index.TryGetValue(new EntityUid(i), out var shape) || shape != shapes[i % shapes.Length])
                Assert.Fail($"Wrong shape for {i}");
        TestContext.Out.WriteLine($"RECON_INDEX count={count} allocated={allocated}");
        Assert.That(allocated, Is.LessThan(4_000_000));
        var distant = new EntityUid(int.MaxValue);
        Assert.That(index.Set(distant, TraceShape.Unknown), Is.True);
        Assert.That(index.ContainsKey(distant), Is.True);
        Assert.That(index.Set(distant, TraceShape.Person), Is.False);
        Assert.That(index.GetValueOrDefault(distant), Is.EqualTo(TraceShape.Person));
        Assert.That(index.Remove(distant), Is.True);
        Assert.That(index.Remove(distant), Is.False);
        for (var i = 1024; i < 2048; i++) Assert.That(index.Remove(new EntityUid(i)), Is.True);
        Assert.That(index.Count, Is.EqualTo(count - 1024));
        Assert.That(index.ContainsKey(new EntityUid(1023)), Is.True);
        Assert.That(index.ContainsKey(new EntityUid(2048)), Is.True);
        Assert.That(index.Set(new EntityUid(1024), TraceShape.Body), Is.True);
        index.Clear();
        Assert.That(index.Count, Is.Zero);
        Assert.That(index.ContainsKey(new EntityUid(1024)), Is.False);
        Assert.That(index.Set(new EntityUid(1024), TraceShape.Item), Is.True);
    }

    [Test]
    public async Task TieredRoundPreservesEveryKindAndPathInOrder()
    {
        const int round = 37;
        var cold = _directory.CreateSubdirectory("cold").FullName;
        var kinds = Enum.GetValues<TraceKind>();
        var user = Guid.Parse("47f36845-983f-4359-8c43-582afbf62501");
        var expected = new List<TraceFact>();
        await using var a = new TraceArchive(Root, archiveDirectory: cold, reserveCheck: () => true);
        // Include all-path pages, a split inside the same tick, and a partial final page.
        for (var i = 0; i < 8195; i++)
        {
            var kind = i < 1025 || i % 3 == 0 ? TraceKind.Move : kinds[i / 3 % kinds.Length];
            var fact = new TraceFact(Epoch + i / 80, (uint)(i / 80), kind,
                41, 100 + i, 17, 18, 3, i / 4f, -i, 1, -3,
                kind == TraceKind.Move ? 0 : i % 9, 0.125f, i + 1, i, $"Запись №{i} Ω", user);
            expected.Add(fact);
            Assert.That(a.TryWrite(round, fact), Is.True);
        }
        a.CloseRound(round, Epoch + 200);
        await Until(() => File.Exists(TraceStorage.Packed(cold, round)) &&
                          !File.Exists(TraceArchive.FileName(Root, round)));
        Assert.That(a.Rejected + a.Lost + a.Unconfirmed + a.Pauses, Is.Zero);
        Assert.That(a.Written, Is.EqualTo(expected.Count));
        using var lease = a.Storage!.Review(round, default, out var path);
        using var db = TraceArchive.Open(path, false);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,data,path FROM blocks ORDER BY id";
        using var reader = cmd.ExecuteReader();
        var actual = new List<TraceFact>();
        while (reader.Read()) actual.AddRange(TraceReader.Rows(reader));
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public async Task TieredStorageClosesDrainsAndReadsThroughOneCache()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        await Seed(cold, 9);
        await using var a = new TraceArchive(Root, limit: 1, archiveDirectory: cold, reserveCheck: () => true);
        Assert.That(a.Capacity, Is.EqualTo(256));
        var storage = a.Storage!;
        Write(a, 10, new(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 1, Detail: "10"),
            new(Epoch + 1, 2, TraceKind.Move, Subject: 1, Map: 1, X: 5));
        await Until(() => a.Written == 2 && storage.Bytes > 0);
        Assert.That(File.Exists(TraceArchive.FileName(cold, 9)), Is.False);
        Assert.That(File.Exists(TraceArchive.FileName(Root, 10)), Is.True);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 10)), Is.False);
        var r = new TraceReader(a);
        var q = new TraceRequest(TraceAction.Seek) { Round = 9, Map = 1 };
        Assert.That(r.Read(q).Markers.Any(m => m.Id == 1 && m.X == 4), Is.True);
        var cache = Path.Combine(Root, "review-cache.db");
        var stamp = File.GetLastWriteTimeUtc(cache);
        Assert.That(File.Exists(cache), Is.True);
        var inv = ItemLogReader.Read(Root, new() { Round = 9, Entity = 1, View = ItemLogView.Inventory }, default, storage);
        Assert.That(inv!.Rows.Single().Entity, Is.EqualTo(2));
        Assert.That(ItemLogReader.Read(Root, new() { Round = 9, Search = "Вещь" }, default, storage)!.Rows.Single().Entity, Is.EqualTo(2));
        var clip = r.Prepare(new TraceRequest(TraceAction.Preview)
            { Round = 9, Map = 1, At = Epoch + 2, Seconds = 1, Radius = 10 });
        Assert.That(clip.Frames.Single().Events.Any(e => e.Kind == TraceKind.Chat), Is.True);
        Assert.That(File.GetLastWriteTimeUtc(cache), Is.EqualTo(stamp));
        Assert.That(a.TryWrite(10, new(Epoch + 2, 3, TraceKind.Checkpoint)), Is.True);
        a.CloseRound(10, Epoch + 3);
        Write(a, 11, new TraceFact(Epoch + 4, 4, TraceKind.Checkpoint));
        await Until(() => a.Written == 4 && !File.Exists(TraceArchive.FileName(Root, 10)));
        Assert.That(File.Exists(TraceStorage.Packed(cold, 10)), Is.True);
        var ten = r.Read(new TraceRequest(TraceAction.Seek) { Round = 10, Map = 1 });
        Assert.That(ten.Markers.Single().X, Is.EqualTo(5));
        Assert.That(ten.End, Is.EqualTo(Epoch + 2));
        Assert.That(r.Read(q).Markers.Any(m => m.Id == 1 && m.X == 4), Is.True);
        Assert.That(Directory.GetFiles(Root, "*cache*.db"), Has.Length.EqualTo(1));
        Assert.That(a.Pauses, Is.Zero);
    }

    [Test]
    public async Task RecoveryAfterMissingHddPreservesPendingAndCurrentRound()
    {
        var cold = Path.Combine(Root, "absent");
        await using (var a = new TraceArchive(Root, archiveDirectory: cold, reserveCheck: () => true))
        {
            Write(a, 2, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
            a.CloseRound(2, Epoch + 1);
            Write(a, 3, new TraceFact(Epoch + 2, 2, TraceKind.Checkpoint));
            await Until(() => a.Written == 2 && a.Storage!.Fault.Length > 0);
            Assert.That(a.Paused, Is.False);
            Assert.That(Directory.Exists(cold), Is.False);
            Assert.That(File.Exists(TraceArchive.FileName(Root, 2)), Is.True);
            Directory.CreateDirectory(cold);
            a.CloseRound(3, Epoch + 3);
            await Until(() => a.Storage!.Fault == "" && File.Exists(TraceStorage.Packed(cold, 3)));
            Assert.That(File.Exists(TraceStorage.Packed(cold, 2)), Is.True);
            Write(a, 4, new TraceFact(Epoch + 4, 3, TraceKind.Checkpoint));
            await Until(() => a.Written == 3);
        }
        Assert.That(File.Exists(TraceArchive.FileName(Root, 4)), Is.True);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 4)), Is.False);
        await using var restart = new TraceArchive(Root, archiveDirectory: cold, reserveCheck: () => true);
        Write(restart, 5, new TraceFact(Epoch + 5, 4, TraceKind.Checkpoint));
        await Until(() => restart.Written == 1 && File.Exists(TraceStorage.Packed(cold, 4)));
        Assert.That(File.Exists(TraceArchive.FileName(Root, 5)), Is.True);
    }

    [Test]
    public async Task TieredRetentionReserveCorruptionAndRestartAreSafe()
    {
        var cold = _directory.CreateSubdirectory("archive").FullName;
        var enough = false;
        var storage = new TraceStorage(Root, cold, 1, _ => enough);
        await Seed(Root, 1);
        await Seed(cold, 2);
        await Seed(Root, 3);
        var source = TraceArchive.FileName(Root, 1);
        var foreign = TraceArchive.FileName(cold, 8);
        await File.WriteAllTextAsync(foreign, "preserve");
        var other = TraceStorage.Packed(cold, 7);
        await File.WriteAllTextAsync(other, "unrelated");
        Assert.Throws<InvalidDataException>(() => storage.Sweep(1, default));
        Assert.That(File.Exists(source), Is.True);
        enough = true;
        var bytes = await File.ReadAllBytesAsync(source);
        storage.Sweep(1, default);
        var packed = TraceStorage.Packed(cold, 1);
        var data = await File.ReadAllBytesAsync(packed);
        Assert.That(data.Length, Is.LessThan(bytes.Length));
        // A crash between publishing the archive and deleting the source must be recoverable.
        await File.WriteAllBytesAsync(source, bytes);
        storage.Sweep(1, default);
        Assert.That(File.Exists(source), Is.False);
        enough = false;
        Assert.Throws<InvalidDataException>(() => storage.Review(1, default, out _));
        enough = true;
        data[16] ^= 1;
        await File.WriteAllBytesAsync(packed, data);
        Assert.Throws<InvalidDataException>(() => storage.Review(1, default, out _));
        Assert.That(File.Exists(Path.Combine(Root, "review-cache.db")), Is.False);
        await File.WriteAllBytesAsync(source, bytes);
        Assert.Throws<InvalidDataException>(() => storage.Sweep(1, default));
        Assert.That(File.Exists(source), Is.True);
        data[16] ^= 1;
        await File.WriteAllBytesAsync(packed, data);
        storage.Sweep(2, default);
        Assert.That(File.Exists(packed), Is.False);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 2)), Is.True);
        Assert.That(File.Exists(TraceArchive.FileName(Root, 3)), Is.True);
        storage.Sweep(8, default);
        Assert.That(await File.ReadAllTextAsync(foreign), Is.EqualTo("preserve"));
        Assert.That(await File.ReadAllTextAsync(other), Is.EqualTo("unrelated"));
        Assert.That(File.Exists(TraceStorage.Packed(cold, 3)), Is.True);
    }

    [Test]
    public async Task FullQueueStillClosesRoundBeforeArchivingAndNewRoundIsIndependent()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        await using var a = new TraceArchive(Root, capacity: 4, archiveDirectory: cold, reserveCheck: () =>
        {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(10));
        });
        try
        {
            Write(a, 2, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(a.CheckpointSaved, Is.False);
            for (var n = 1; n <= 4; n++)
                Write(a, 2, new TraceFact(Epoch + n, 2, TraceKind.Drop, Subject: n));
            Assert.That(a.TryWrite(2, new(Epoch + 5, 3, TraceKind.Move)), Is.False);
            a.CloseRound(2, Epoch + 10);
            Assert.That(File.Exists(TraceStorage.Packed(cold, 2)), Is.False);
        }
        finally { release.Set(); }
        await Until(() => a.CheckpointSaved && a.Written == 5 && File.Exists(TraceStorage.Packed(cold, 2)));
        Write(a, 3, new TraceFact(Epoch + 20, 6, TraceKind.Checkpoint));
        await Until(() => a.Written == 6 && a.CheckpointSaved);
        var r = new TraceReader(a);
        Assert.That(r.Read(new TraceRequest(TraceAction.Seek) { Round = 2, Map = 1 }).Status, Does.Contain("Пробел"));
        Assert.That(r.Read(new TraceRequest(TraceAction.Seek) { Round = 3, Map = 1 }).Status, Does.Not.Contain("Пробел"));
        Assert.That(a.Lost, Is.Zero);
    }

    [Test]
    public async Task OpenReviewDefersSourceDeletionUntilReaderCloses()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        await Seed(Root, 5);
        var storage = new TraceStorage(Root, cold, 1000000000, _ => true);
        var read = storage.Review(5, default, out var file);
        Assert.That(file, Is.EqualTo(TraceArchive.FileName(Root, 5)));
        try
        {
            await Task.Run(() => storage.Sweep(5, default)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(File.Exists(file), Is.True);
            Assert.That(storage.Pending.Count, Is.EqualTo(1));
        }
        finally { read.Dispose(); }
        storage.Sweep(5, default);
        Assert.That(File.Exists(file), Is.False);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 5)), Is.True);
    }

    [Test]
    public async Task DrainWaitsForFinalPageAndReportsStalledWriter()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        await using var a = new TraceArchive(Root, capacity: 4, reserveCheck: () =>
        {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(5));
        });
        Write(a, 2, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
        Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(a.TryWrite(2, new(Epoch + 1, 2, TraceKind.Drop)), Is.True);
        var draining = Task.Run(() => a.Drain(TimeSpan.FromSeconds(5)));
        try
        {
            await Until(() => a.Backlog == 1);
            Assert.That(draining.IsCompleted, Is.False);
            Assert.That(a.Unconfirmed, Is.EqualTo(2));
        }
        finally { release.Set(); }
        Assert.That(await draining, Is.True);
        Assert.That(a.Written, Is.EqualTo(2));
        Assert.That(a.Unconfirmed, Is.Zero);

        await using var broken = new TraceArchive(Root, capacity: 4, reserveCheck: () => false);
        Write(broken, 3, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
        await Until(() => broken.Paused);
        Assert.That(broken.Drain(TimeSpan.FromMilliseconds(80)), Is.False);
        await broken.Completion;
        Assert.That(broken.Lost, Is.EqualTo(1));
        Assert.That(broken.Unconfirmed, Is.EqualTo(1));
    }

    [Test]
    public async Task VolumeFaultStaysPausedAcrossRoundsAndGapStartsAtNewRound()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        var ready = false;
        await using var a = new TraceArchive(Root, capacity: 4, reserveCheck: () => Volatile.Read(ref ready), archiveDirectory: cold);
        Write(a, 8, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
        await Until(() => a.Paused);
        a.CloseRound(8, Epoch + 100);
        a.BeginRound(Epoch + 200);
        Assert.That(a.Paused, Is.True);
        Assert.That(a.TryWrite(9, new(Epoch + 300, 2, TraceKind.Drop)), Is.False);
        Assert.That(a.Resume(9, Epoch + 400, 2), Is.False);
        Volatile.Write(ref ready, true);
        await Until(() => a.Written == 1 && a.Fault == "" && File.Exists(TraceStorage.Packed(cold, 8)));
        Assert.That(a.Resume(9, Epoch + 500, 3), Is.True);
        Write(a, 9, new TraceFact(Epoch + 700, 4, TraceKind.Checkpoint));
        await Until(() => a.Written == 4);
        using var db = TraceArchive.Open(TraceArchive.FileName(Root, 9), false);
        Assert.That(TraceReader.Bounds(db).Start, Is.EqualTo(Epoch + 200));
        Assert.That(a.Deferred, Is.Zero);
    }

    [Test]
    public async Task BrokenRoundIsIsolatedAndRestartRestoresExactlyOnce()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        var source = TraceArchive.FileName(Root, 8);
        await Seed(Root, 8);
        var original = await File.ReadAllBytesAsync(source);
        await File.WriteAllTextAsync(source, "broken database");
        await using (var a = new TraceArchive(Root, capacity: 4, reserveCheck: () => true, archiveDirectory: cold))
        {
            Write(a, 8, new TraceFact(Epoch + 10, 4, TraceKind.Spawn, Subject: 7, Detail: "Семь") { Prototype = "Seven" });
            Write(a, 8, new TraceFact(Epoch + 11, 5, TraceKind.Move, Subject: 7, Map: 1, X: 2));
            await Until(() => a.Paused);
            a.CloseRound(8, Epoch + 20);
            a.BeginRound(Epoch + 30);
            await Until(() => a.Deferred == 2 && a.Fault == "" && a.Storage!.Pending.Failed == 8);
            Assert.That(File.Exists(TraceStorage.Packed(cold, 8)), Is.False);
            Assert.That(File.Exists(TraceRecovery.Name(source)), Is.True);
            Assert.That(a.Resume(9, Epoch + 40, 6), Is.True);
            Write(a, 9, new TraceFact(Epoch + 41, 7, TraceKind.Checkpoint));
            await Until(() => a.Written == 3);
            Assert.That(a.Unconfirmed, Is.Zero);
        }
        Assert.That(await File.ReadAllTextAsync(source), Is.EqualTo("broken database"));
        await File.WriteAllBytesAsync(source, original);
        Assert.Throws<IOException>(() => TraceRecovery.Restore(source, default, () => throw new IOException("after commit")));
        Assert.That(File.Exists(TraceRecovery.Name(source)), Is.True);
        var restart = new TraceStorage(Root, cold, long.MaxValue, _ => true);
        restart.Sweep(8, default);
        Assert.That(File.Exists(TraceRecovery.Name(source)), Is.False);
        using var lease = restart.Review(8, default, out var file);
        using var db = TraceArchive.Open(file, false);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM blocks";
        Assert.That((long)cmd.ExecuteScalar()!, Is.EqualTo(4)); // seed, spawn, move, final gap
        cmd.CommandText = "SELECT prototype FROM names WHERE entity=7";
        Assert.That(cmd.ExecuteScalar(), Is.EqualTo("Seven"));
        var world = new TraceWorld();
        TraceReader.Restore(db, world, long.MaxValue);
        Assert.That(world.Get(7).X, Is.EqualTo(2));
        Assert.That(world.Gap, Is.True);
    }

    [Test]
    public async Task BackgroundSnapshotDoesNotDelayWritesOrIncludeLaterBlocksAtSameTime()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        await using var a = Open();
        a.Snapshots.BeforeEncode = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        Write(a, 1, new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 3, Map: 1));
        var at = Epoch + 1_800_000;
        Write(a, 1, new TraceFact(at, 2, TraceKind.Move, Subject: 3, Map: 1, X: 5));
        Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
        try
        {
            for (var n = 0; n < 128; n++)
                Write(a, 1, new TraceFact(at, 2, TraceKind.Move, Subject: 3, Map: 1, X: 6 + n));
            await Until(() => a.Written == 130);
            Assert.That(a.Snapshots.Busy, Is.True);
            Assert.That(a.Pauses, Is.Zero);
        }
        finally { release.Set(); }
        await Until(() => !a.Snapshots.Busy);
        Assert.That(a.Snapshots.Fault, Is.Empty);
        using var db = TraceArchive.Open(TraceArchive.FileName(Root, 1), false);
        var snap = new TraceWorld();
        Assert.That(TraceReader.LoadBase(db, snap, at), Is.EqualTo(2));
        Assert.That(snap.Get(3).X, Is.EqualTo(5));
        var latest = new TraceWorld();
        TraceReader.Restore(db, latest, at);
        Assert.That(latest.Get(3).X, Is.EqualTo(133));
    }

    [Test]
    public async Task InterruptedPublicationAndCacheAttemptsDoNotBlockRetries()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        await Seed(Root, 5);
        var storage = new TraceStorage(Root, cold, long.MaxValue, _ => true);
        var archive = TraceStorage.Packed(cold, 5);
        var cache = Path.Combine(Root, "review-cache.db");
        var old = archive + ".partial";
        var orphan = archive + $".dl-work-{Guid.NewGuid():N}.partial";
        var orphanCache = cache + $".dl-work-{Guid.NewGuid():N}.partial";
        // An older attempt still held open on Windows cannot be deleted yet.
        var locked = archive + $".dl-work-{Guid.NewGuid():N}.partial";
        using var holder = new FileStream(locked, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await File.WriteAllTextAsync(old, "");
        await File.WriteAllTextAsync(orphan, "truncated");
        await File.WriteAllTextAsync(orphanCache, "");
        await File.WriteAllTextAsync(cache + ".partial", "foreign");
        storage.Publish = (temp, final) =>
        {
            File.Move(temp, final);
            throw new IOException("directory sync failed");
        };
        Assert.Throws<InvalidDataException>(() => storage.Sweep(5, default));
        Assert.That(File.Exists(archive), Is.True);
        Assert.That(File.Exists(TraceArchive.FileName(Root, 5)), Is.True);
        Assert.That(File.Exists(orphan), Is.False);
        storage.Publish = null;
        storage.Sweep(5, default);
        Assert.That(File.Exists(TraceArchive.FileName(Root, 5)), Is.False);
        using var read = storage.Review(5, default, out var file);
        Assert.That(file, Is.EqualTo(cache));
        Assert.That(File.Exists(orphanCache), Is.False);
        Assert.That(File.Exists(old), Is.True);
        Assert.That(await File.ReadAllTextAsync(cache + ".partial"), Is.EqualTo("foreign"));
    }

    [Test]
    public async Task CacheSharesReadersAndCancelledWaitDoesNotBlockUnrelatedArchive()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        var storage = new TraceStorage(Root, cold, long.MaxValue, _ => true);
        for (var id = 1; id <= 3; id++) await Seed(Root, id);
        storage.Sweep(2, default);
        using var read = storage.Review(1, default, out var first);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var same = storage.Review(1, limit.Token, out var other);
        Assert.That(other, Is.EqualTo(first));
        var waiting = Task.Run(() =>
        {
            using var next = storage.Review(2, limit.Token, out _);
        });
        try
        {
            await Task.Delay(150);
            Assert.That(waiting.IsCompleted, Is.False);
            await Task.Run(() => storage.Sweep(3, default)).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.That(File.Exists(TraceStorage.Packed(cold, 3)), Is.True);
        }
        finally { limit.Cancel(); }
        Assert.CatchAsync<OperationCanceledException>(async () => await waiting);
        Assert.That(File.Exists(first), Is.True);
        Assert.That(storage.Loading, Is.Zero);
    }

    [Test]
    public async Task DiskPressureEvictsOldestEligibleArchiveAndProtectsLastAndOpen()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        var pressure = false;
        long Free(string root) => root == cold && pressure && File.Exists(TraceStorage.Packed(cold, 2)) ? 0 : 1_000_000;
        var storage = new TraceStorage(Root, cold, long.MaxValue, headroom: Free);
        for (var id = 1; id <= 4; id++) await Seed(Root, id);
        storage.Sweep(3, default);
        using var read = storage.Review(1, default, out _);
        pressure = true;
        storage.Sweep(4, default);
        Assert.That(storage.Evicted, Is.EqualTo(1));
        Assert.That(storage.LastEvicted, Is.EqualTo(2));
        Assert.That(File.Exists(TraceStorage.Packed(cold, 1)), Is.True);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 2)), Is.False);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 3)), Is.True);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 4)), Is.True);
        Assert.That(storage.Pending.Count, Is.Zero);
    }

    [Test]
    public async Task PressureWithOnlyLastArchiveKeepsBothCopiesAndReportsPending()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        long free = 1_000_000;
        var storage = new TraceStorage(Root, cold, long.MaxValue, headroom: _ => free);
        await Seed(Root, 1);
        await Seed(Root, 2);
        storage.Sweep(1, default);
        free = 0;
        Assert.Throws<InvalidDataException>(() => storage.Sweep(2, default));
        Assert.That(storage.Evicted, Is.Zero);
        Assert.That(storage.Pending.Count, Is.EqualTo(1));
        Assert.That(storage.Pending.Bytes, Is.Positive);
        Assert.That(storage.Pending.Failed, Is.EqualTo(2));
        Assert.That(File.Exists(TraceStorage.Packed(cold, 1)), Is.True);
        Assert.That(File.Exists(TraceArchive.FileName(Root, 2)), Is.True);
    }

    [Test]
    public async Task CorruptNewestArchiveDoesNotDisplaceLastVerifiedRound()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        await Seed(Root, 1);
        await Seed(Root, 2);
        new TraceStorage(Root, cold, long.MaxValue, _ => true).Sweep(2, default);
        var bad = TraceStorage.Packed(cold, 2);
        var data = await File.ReadAllBytesAsync(bad);
        data[16] ^= 1;
        await File.WriteAllBytesAsync(bad, data);
        new TraceStorage(Root, cold, 1, _ => true).Sweep(2, default);
        Assert.That(File.Exists(TraceStorage.Packed(cold, 1)), Is.True);
        Assert.That(File.Exists(bad), Is.True);
    }

    [Test]
    public async Task ShutdownDrainsHotPagesWhileColdPublicationIsBlocked()
    {
        var cold = _directory.CreateSubdirectory("hdd").FullName;
        await Seed(Root, 1);
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        await using var a = new TraceArchive(Root, capacity: 4, reserveCheck: () => true, archiveDirectory: cold);
        a.Storage!.Publish = (temp, final) =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            TraceDurability.Publish(temp, final);
        };
        Write(a, 2, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(a.TryWrite(2, new(Epoch + 1, 2, TraceKind.Pickup)), Is.True);
            a.FinishRound(2, Epoch + 2, false);
            Assert.That(a.Drain(TimeSpan.FromSeconds(2)), Is.True);
            Assert.That(a.Written, Is.EqualTo(2));
            Assert.That(a.Lost, Is.Zero);
            Assert.That(File.Exists(TraceArchive.FileName(Root, 2)), Is.True);
            Assert.That(File.Exists(TraceStorage.Packed(cold, 2)), Is.False);
        }
        finally { release.Set(); }
    }

    [Test]
    public async Task OverflowWaitsForHeadroomAndResumesWithOneGap()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        await using var a = new TraceArchive(Root, capacity: 4, reserveCheck: () =>
        {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(10));
        });
        try
        {
            Write(a, 8, new TraceFact(Epoch, 1, TraceKind.Checkpoint));
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            for (var n = 1; n <= 4; n++)
                Write(a, 8, new TraceFact(Epoch + n, 2, TraceKind.Door));
            Assert.That(a.TryWrite(8, new(Epoch + 5, 3, TraceKind.Move)), Is.False);
            Assert.That(a.Backlog, Is.EqualTo(4));
            Assert.That(a.Resume(8, Epoch + 6, 4), Is.False);
            Assert.That(a.TryWrite(8, new(Epoch + 7, 5, TraceKind.Drop)), Is.False);
            Assert.That(a.Rejected, Is.EqualTo(2));
        }
        finally { release.Set(); }
        await Until(() => a.Written == 5);
        Assert.That(a.Resume(8, Epoch + 1005, 6), Is.True);
        Write(a, 8, new TraceFact(Epoch + 1010, 7, TraceKind.Checkpoint));
        await Until(() => a.Written == 8);
        Assert.That(a.Pauses, Is.EqualTo(1));
        Assert.That(a.PausedMs, Is.EqualTo(1000));
        Assert.That(a.Peak, Is.EqualTo(4));
        Assert.That(new TraceReader(a).Read(new TraceRequest(TraceAction.Seek)
            { Round = 8, At = Epoch + 50, Map = 1 }).Status, Does.Contain("Пробел"));
        Assert.That(ReconstructionSystem.ScanBudget(32, 256), Is.LessThan(ReconstructionSystem.ScanBudget(0, 256)));
        Assert.That(ReconstructionSystem.ScanBudget(64, 256), Is.LessThan(ReconstructionSystem.ScanBudget(32, 256)));
        Assert.That(ReconstructionSystem.ScanBudget(128, 256), Is.Zero);
    }

    [Test]
    public async Task MissingArchiveVolumeIsNeverCreatedAndPendingPageWaitsForItsReturn()
    {
        var mount = Path.Combine(Root, "not-mounted");
        await using var archive = new TraceArchive(mount, capacity: 4, reserveCheck: () => true);
        Write(archive, 9, new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 4, Map: 1));
        await Until(() => archive.Paused);
        Assert.That(Directory.Exists(mount), Is.False);
        Assert.That(archive.Written, Is.Zero);
        Directory.CreateDirectory(mount);
        await Until(() => archive.Written == 1 && string.IsNullOrEmpty(archive.Fault));
        Assert.That(archive.Resume(9, Epoch + 3000, 7), Is.True);
        Assert.That(File.Exists(TraceArchive.FileName(mount, 9)), Is.True);
    }

    [Test]
    public async Task FailurePausesWithoutBlockingAndResumeMarksTheMissingInterval()
    {
        var ready = false;
        await using (var archive = new TraceArchive(Root, capacity: 4, reserveCheck: () => Volatile.Read(ref ready)))
        {
            Write(archive, 8, new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 1));
            await Until(() => archive.Paused);
            Assert.That(archive.TryWrite(8, new(Epoch + 1000, 5, TraceKind.Move, Subject: 1, X: 50)), Is.False);
            Volatile.Write(ref ready, true);
            await Until(() => archive.Written == 1 && string.IsNullOrEmpty(archive.Fault));
            Assert.That(archive.Resume(8, Epoch + 3000, 7), Is.True);
            Write(archive, 8,
                new(Epoch + 3001, 8, TraceKind.Spawn, Subject: 2, Map: 1, X: 12),
                new(Epoch + 3002, 9, TraceKind.Checkpoint));
        }
        var reader = new TraceReader(Root);
        var gap = reader.Read(new TraceRequest(TraceAction.Seek) { Round = 8, At = Epoch + 1500, Map = 1 });
        Assert.That(gap.Markers, Is.Empty);
        Assert.That(gap.Status, Does.Contain("Пробел"));
        var restored = reader.Read(new TraceRequest(TraceAction.Seek) { Round = 8, Map = 1 });
        Assert.That(restored.Markers.Select(m => m.Id), Is.EqualTo(new[] { 2 }));
    }

    [Test]
    public async Task EvidenceContainsOnlyTheSelectedAreaAndSupportsLocalRevocationAndExpiry()
    {
        var user = Guid.NewGuid();
        await using (var archive = Open())
        {
            Write(archive, 25,
                new(Epoch, 1, TraceKind.Spawn, Subject: 1, Map: 1, Count: (int)TraceShape.Person, Detail: "Свидетель"),
                new(Epoch, 1, TraceKind.Attach, Subject: 1, User: user, Detail: "PrivateAccount"),
                new(Epoch, 1, TraceKind.Spawn, Subject: 2, Map: 1, X: 35, Count: (int)TraceShape.Person, Detail: "FarAway"),
                new(Epoch, 1, TraceKind.Checkpoint),
                new(Epoch + 1, 2, TraceKind.Chat, Actor: 2, Detail: "RemoteMessage"),
                new(Epoch + 1, 2, TraceKind.Log, Actor: 1, Map: 1, Detail: "PrivateLog"),
                new(Epoch + 2, 3, TraceKind.Chat, Actor: 1, Map: 1, Detail: "LocalMessage"),
                new(Epoch + 3, 4, TraceKind.Ray, Actor: 1, Subject: 3, Map: 1, X: 1, EndX: 125));
        }
        var clip = new TraceReader(Root).Prepare(new TraceRequest(TraceAction.Preview)
            { Round = 25, Map = 1, At = Epoch + 3, Seconds = 1, Radius = 10 });
        var frame = clip.Frames.Single();
        Assert.That(frame.Markers.Single().Id, Is.EqualTo(1));
        Assert.That(frame.Events.Single(e => e.Kind == TraceKind.Ray).EndX, Is.EqualTo(10).Within(0.001));
        Assert.That(frame.Events.Single(e => e.Kind == TraceKind.Chat).Text, Is.EqualTo("LocalMessage"));
        Assert.That(frame.Events.Any(e => e.Kind is TraceKind.Log or TraceKind.Attach), Is.False);
        var link = TraceEvidence.Publish(Root, clip, 1, Epoch);
        var path = Path.Combine(Root, link.Id + ".json");
        var json = await File.ReadAllTextAsync(path);
        foreach (var secret in new[] { "PrivateAccount", "PrivateLog", "RemoteMessage", "FarAway", user.ToString(), user.ToString("N") })
            Assert.That(json, Does.Not.Contain(secret));
        TraceEvidence.Revoke(Root, link.Id);
        Assert.That(File.Exists(path), Is.False);
        var second = TraceEvidence.Publish(Root, clip, 1, Epoch);
        var secondPath = Path.Combine(Root, second.Id + ".json");
        TraceEvidence.Prune(Root, second.Expires - 1);
        Assert.That(File.Exists(secondPath), Is.True);
        TraceEvidence.Prune(Root, second.Expires);
        Assert.That(File.Exists(secondPath), Is.False);
    }

    [Test]
    public async Task RotationEvictsOnlyClosedRoundsAndReducesOldPathsBeforeActions()
    {
        var unrelated = Path.Combine(Root, "trace-user.db");
        var foreign = Path.Combine(Root, "trace-00000008.db");
        var foreignDatabase = Path.Combine(Root, "trace-00000009.db");
        await File.WriteAllTextAsync(unrelated, "preserve");
        await File.WriteAllTextAsync(foreign, "unrelated data in a file named like a round");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = foreignDatabase, Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TABLE unrelated (value TEXT); INSERT INTO unrelated VALUES('keep');";
            cmd.ExecuteNonQuery();
        }
        var originalDatabase = await File.ReadAllBytesAsync(foreignDatabase);
        await using (var archive = Open(1))
        {
            Write(archive, 2, new TraceFact(Epoch, 1, TraceKind.Spawn, Subject: 55, Map: 3));
            Write(archive, 3,
                new(Epoch + 100, 2, TraceKind.Spawn, Subject: 1, Map: 3),
                new(Epoch + 120, 3, TraceKind.Move, Subject: 1, Map: 3, X: 12),
                new(Epoch + 130, 4, TraceKind.Pickup, Actor: 1, Subject: 100));
            Write(archive, 3, new TraceFact(Epoch + 60_000, 5, TraceKind.Checkpoint));
        }
        Assert.That(File.Exists(TraceArchive.FileName(Root, 2)), Is.False);
        Assert.That(await File.ReadAllTextAsync(unrelated), Is.EqualTo("preserve"));
        Assert.That(await File.ReadAllTextAsync(foreign), Is.EqualTo("unrelated data in a file named like a round"));
        Assert.That(await File.ReadAllBytesAsync(foreignDatabase), Is.EqualTo(originalDatabase));
        var frame = new TraceReader(Root).Read(new TraceRequest(TraceAction.History) { Round = 3, Selected = 100 });
        Assert.That(frame.Events.Single().Kind, Is.EqualTo(TraceKind.Pickup));
        Assert.That(frame.Status, Does.Contain("ротации"));
    }

    [Test, Explicit("Hold two million live entities plus floor tiles in a worker and a restored reader. No ECS.")]
    public void TwoMillionSimultaneousObjects()
    {
        const int entities = 2_000_000, grids = 4000, maps = 16, players = 200, items = 100_000;
        const int edge = 28, frames = 256, lookups = 250_000;
        const int firstPlayer = grids + 1, firstItem = firstPlayer + players;
        var baseline = GC.GetTotalMemory(true);
        var world = new TraceWorld();
        var clock = Stopwatch.StartNew();
        for (var index = 0; index < grids; index++)
        {
            var origin = index / maps;
            world.Apply(new(Epoch, 1, TraceKind.Grid, Subject: index + 1, Map: index % maps + 1,
                X: origin % 32 * 128, Y: origin / 32 * 128, Value: index * 0.01f, Detail: "Судно"));
            for (var x = 0; x < edge; x++)
            for (var y = 0; y < edge; y++)
                world.Apply(new(Epoch, 1, TraceKind.Floor, Subject: index + 1, X: x - edge / 2, Y: y - edge / 2, Count: 1));
        }
        for (var id = firstPlayer; id <= entities; id++)
        {
            var offset = id - firstPlayer;
            var cell = offset / grids;
            var (shape, label) = id < firstItem ? (TraceShape.Person, "Игрок")
                : id < firstItem + items ? (TraceShape.Item, "Ящик с грузом")
                : (cell % 4) switch
                {
                    0 => (TraceShape.Wall, "Стена"),
                    1 => (TraceShape.Equipment, "Оборудование"),
                    2 => (TraceShape.Window, "Окно"),
                    _ => (TraceShape.Door, "Шлюз"),
                };
            world.Apply(new(Epoch, 1, TraceKind.Spawn, Subject: id, Target: offset % grids + 1,
                Map: offset % maps + 1, X: cell % edge - edge / 2 + 0.5f, Y: cell / edge - edge / 2 + 0.5f,
                Count: (int)shape, Detail: label));
            if (shape == TraceShape.Person)
                world.Apply(new(Epoch, 1, TraceKind.Attach, Subject: id, User: Guid.NewGuid()));
            if (shape != TraceShape.Item) continue;
            world.Apply(new(Epoch, 1, TraceKind.Stack, Subject: id, Count: id % 30 + 1));
            var k = id - firstItem;
            if (k < players * 20)
                world.Apply(new(Epoch, 1, TraceKind.Insert, Subject: id,
                    Target: k < players ? firstPlayer + k : firstItem + k % players, Detail: k < players ? "back" : "bag"));
        }
        var buildMs = clock.Elapsed.TotalMilliseconds;
        Assert.That(world.Objects, Is.EqualTo(entities));
        var workerManagedBytes = GC.GetTotalMemory(true) - baseline;
        clock.Restart();
        var snapshot = TraceCodec.Encode(world.Snapshot(Epoch), Epoch);
        var snapshotMs = clock.Elapsed.TotalMilliseconds;
        var beforeLoad = GC.GetTotalMemory(true);
        var reader = new TraceWorld();
        clock.Restart();
        foreach (var fact in TraceCodec.Decode(snapshot)) reader.Apply(fact);
        var loadMs = clock.Elapsed.TotalMilliseconds;
        var readerManagedBytes = GC.GetTotalMemory(true) - beforeLoad;
        Assert.That(reader.Objects, Is.EqualTo(entities));
        Assert.That(reader.Root(firstItem + players), Is.EqualTo(firstPlayer));
        Assert.That(reader.Amount(firstItem), Is.EqualTo(firstItem % 30 + 1));
        Assert.That(reader.Resolve(firstItem + players), Is.EqualTo(world.Resolve(firstPlayer)));
        clock.Restart();
        long checksum = 0;
        for (var i = 0; i < lookups; i++)
            checksum += reader.Resolve((int)(i * 104729L % entities) + 1).Map;
        var resolveMs = clock.Elapsed.TotalMilliseconds;
        Assert.That(checksum, Is.GreaterThanOrEqualTo(lookups));
        var times = new double[frames];
        long markers = 0;
        var allocation = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < frames; i++)
        {
            var (map, center) = reader.Resolve(i * 83 % grids + 1);
            clock.Restart();
            var area = reader.Area(map, center, 22).Take(3501).ToArray();
            times[i] = clock.Elapsed.TotalMilliseconds;
            markers += area.Length;
        }
        var frameAllocatedBytes = (GC.GetAllocatedBytesForCurrentThread() - allocation) / frames;
        Assert.That(markers, Is.GreaterThan(frames * edge * edge));
        using var process = Process.GetCurrentProcess();
        TestContext.Out.WriteLine("RECON_WORLD " + JsonSerializer.Serialize(new
        {
            entities, grids, maps, players, items, tiles = grids * edge * edge, buildMs,
            workerManagedBytes, snapshotBytes = snapshot.Length, snapshotMs, loadMs, readerManagedBytes,
            lookups, resolveMs, frames, meanMarkers = markers / (double)frames, frameAllocatedBytes,
            meanAreaMs = times.Average(), p99AreaMs = times.Order().ElementAt((int)Math.Ceiling(0.99 * frames) - 1),
            peakProcessWorkingSetBytes = process.PeakWorkingSet64,
        }));
        GC.KeepAlive(snapshot);
        GC.KeepAlive(world);
        GC.KeepAlive(reader);
    }

    [Test, Explicit("Exercise seven virtual days and two million distinct entities on disk. No game server.")]
    public async Task SevenDaysTwoMillionEntities()
    {
        const int entities = 2_000_000, window = 4096, players = 200;
        const long weekMs = 7L * 24 * 60 * 60 * 1000;
        var clock = Stopwatch.StartNew();
        var allocated = GC.GetTotalAllocatedBytes(true);
        var highWater = 0;
        long expected = 0;
        var journal = Open();
        await using (journal)
        {
            void Push(TraceFact row)
            {
                if (!journal.TryWrite(42, row))
                    throw new InvalidOperationException($"Worker unavailable at {expected}, {journal.Fault}");
                expected++;
            }
            for (var i = 1; i <= players; i++)
                Push(new(Epoch, 1, TraceKind.Spawn, Subject: i, Map: 1, Count: (int)TraceShape.Person, Detail: "Игрок"));
            Push(new(Epoch, 1, TraceKind.Checkpoint));
            for (var i = 0; i < entities; i++)
            {
                if ((i & 255) == 0)
                {
                    highWater = Math.Max(highWater, journal.Backlog);
                    // Pace the synthetic producer by queue occupancy. This benchmark measures
                    // archive throughput, independent of the in-game tick and disk failure test.
                    while (journal.Backlog >= 40 && !journal.Paused)
                        await Task.Delay(2);
                }
                var at = Epoch + i * weekMs / (entities - 1);
                var tick = (uint)((at - Epoch) * 30 / 1000);
                var id = players + 1 + i;
                Push(new(at, tick, TraceKind.Spawn, Subject: id, Map: 1, X: i % 1024, Y: i / 1024,
                    Count: (int)TraceShape.Item, Detail: "Металлическая деталь"));
                if (i >= window) Push(new(at, tick, TraceKind.End, Subject: id - window));
                if (i % 8 == 0)
                    Push(new(at, tick, TraceKind.Move, Subject: i / 8 % players + 1, Map: 1, X: i % 100, Y: i % 41));
                if (i % 32 == 0)
                    Push(new(at, tick, TraceKind.Pickup, Actor: i % players + 1, Subject: id));
            }
        }
        Assert.That(journal.Fault, Is.Empty);
        Assert.That(journal.Written, Is.EqualTo(expected));
        Assert.That(journal.Lost, Is.Zero);
        var elapsed = clock.Elapsed.TotalSeconds;
        var bytes = _directory.EnumerateFiles().Sum(f => f.Length);
        var reader = new TraceReader(Root);
        clock.Restart();
        var end = reader.Read(new TraceRequest(TraceAction.Follow) { Round = 42, Selected = entities + players });
        var seekEndMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var mid = reader.Read(new TraceRequest(TraceAction.Follow) { Round = 42, At = Epoch + weekMs / 2, Selected = 1 });
        var seekMidMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var history = reader.Read(new TraceRequest(TraceAction.History) { Round = 42, Selected = 1 + players });
        var historyMs = clock.Elapsed.TotalMilliseconds;
        Assert.That(end.End - end.Start, Is.EqualTo(weekMs));
        Assert.That(end.Markers.Any(m => m.Id == entities + players), Is.True);
        Assert.That(mid.Markers.Any(m => m.Id == 1), Is.True);
        Assert.That(history.Events.Any(e => e.Kind == TraceKind.Pickup), Is.True);
        TestContext.Out.WriteLine("RECON_WEEK " + JsonSerializer.Serialize(new
        {
            entities, simultaneousItems = window, players, events = expected, bytes, elapsed, highWater,
            rowsPerSecond = expected / elapsed, seekEndMs, seekMidMs, historyMs,
            allocated = GC.GetTotalAllocatedBytes(true) - allocated,
        }));
    }
}
