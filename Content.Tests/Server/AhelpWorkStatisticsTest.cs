using System;
using System.IO;
using System.Linq;
using Content.Server._DeepLagoon.Ahelp;
using Content.Shared._DeepLagoon.Ahelp;
using Microsoft.Data.Sqlite;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class AhelpWorkStatisticsTest
{
    private static readonly long Start = AhelpStore.WorkStatisticsStart;
    private static readonly Guid Admin = Guid.NewGuid();
    private static Guid Create(AhelpStore store, long at, bool claim = true)
    {
        var player = Guid.NewGuid();
        var ticket = store.Send(default, player, "Player", player, "Player", false, false, "help", Guid.NewGuid().ToString(), at - 2).Event!.Ticket.Id;
        if (claim) Assert.That(store.Change(ticket, Admin, "Admin", AhelpAction.Claim, "", Guid.NewGuid().ToString(), at - 1).Applied, Is.True);
        return ticket;
    }

    [TestCase(AhelpAction.Resolve)]
    [TestCase(AhelpAction.Reject)]
    public void VerdictIsCountedAtDecisionTimeOnceEvenIfDiscordCompletesNextDay(AhelpAction action)
    {
        using var store = new AhelpStore(":memory:");
        var at = Start + 86399;
        var ticket = Create(store, at);
        store.Reserve(ticket);
        var origin = "discord:123:456";
        Assert.That(store.Change(ticket, Admin, "Admin", action, "reason", origin, at).Applied, Is.True);
        Assert.That(store.Change(ticket, Admin, "Admin", action, "reason", origin, at + 10).Applied, Is.False);
        store.Complete(ticket, at + 60);
        store.Complete(ticket, at + 120);
        var count = store.ReadWorkStatistics(Start, Start + 86400).Counts.Single();
        Assert.That(count.Author, Is.EqualTo(Admin));
        Assert.That(count.Resolved, Is.EqualTo(action == AhelpAction.Resolve ? 1 : 0));
        Assert.That(count.Rejected, Is.EqualTo(action == AhelpAction.Reject ? 1 : 0));
        Assert.That(store.ReadWorkStatistics(Start + 86400, Start + 172800).Counts, Is.Empty);
    }

    [Test]
    public void PlayerSystemClosuresMessagesAndClaimsAreNotAcceptedWork()
    {
        using var store = new AhelpStore(":memory:");
        Create(store, Start + 10); // Only claimed.
        var ticket = Create(store, Start + 20);
        var player = store.Get(ticket)!.Player;
        store.Send(ticket, player, "Player", Admin, "Admin", true, false, "answer", "answer", Start + 21);
        store.CloseByPlayer(ticket, player, "Player", "player-close", Start + 22);
        ticket = Create(store, Start + 30);
        store.Change(ticket, Admin, "Admin", AhelpAction.Close, "closed", "admin-close", Start + 31);
        Create(store, Start + 40);
        store.CloseOpenTickets("round ended", Start + 50);
        ticket = Create(store, Start - 1);
        store.Change(ticket, Admin, "Admin", AhelpAction.Resolve, "", "old-resolve", Start - 1);
        Assert.That(store.ReadWorkStatistics(Start - 86400, Start + 86400).Counts, Is.Empty);
    }

    [Test]
    public void DecisionsAndCoverageSurviveRoundResetRestartAndLegacyBackfill()
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, ".local", "codex", "ahelp-work-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "ahelp.db");
        try
        {
            using (var store = new AhelpStore(path))
            {
                var ticket = Create(store, Start + 100);
                store.Reserve(ticket);
                store.Change(ticket, Admin, "Admin", AhelpAction.Reject, "reason", "reject", Start + 100);
                store.Complete(ticket, Start + 200);
            }
            // Simulate the real pre-upgrade schema, where only this round's conversation survives.
            using (var legacy = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                legacy.Open();
                using var command = legacy.CreateCommand();
                command.CommandText = "DROP TABLE ahelp_work; DELETE FROM ahelp_state WHERE name='work_tracking_since'";
                command.ExecuteNonQuery();
            }
            long coverage;
            using (var migrated = new AhelpStore(path))
            {
                var result = migrated.ReadWorkStatistics(Start, Start + 86400);
                coverage = result.TrackingSince;
                Assert.That(result.Counts.Single().Rejected, Is.EqualTo(1));
                migrated.ResetRound("next");
                Assert.That(migrated.ReadWorkStatistics(Start, Start + 86400).Counts.Single().Rejected, Is.EqualTo(1));
            }
            using var reopened = new AhelpStore(path);
            Assert.That(reopened.ReadWorkStatistics(Start, Start + 86400).TrackingSince, Is.EqualTo(coverage));
            Assert.That(reopened.ReadWorkStatistics(Start, Start + 86400).Counts.Single().Rejected, Is.EqualTo(1));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Test]
    public void ImportIsIdempotentAndAConflictRollsBackTheWholeBatch()
    {
        using var store = new AhelpStore(":memory:");
        var one = new AhelpStore.WorkCompletion(Guid.NewGuid(), Admin, 3, Start);
        var two = one with { Ticket = Guid.NewGuid(), At = Start + 1 };
        store.ImportWork([one]); store.ImportWork([one]);
        Assert.Throws<InvalidOperationException>(() => store.ImportWork([two, one with { Outcome = 4 }]));
        Assert.That(store.ReadWorkStatistics(Start, Start + 86400).Counts.Single().Resolved, Is.EqualTo(1));
        Assert.Throws<ArgumentException>(() => store.ImportWork([one with { Ticket = Guid.NewGuid(), At = Start - 1 }]));
    }
}
