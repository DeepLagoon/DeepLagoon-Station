using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.DiscordLink;
using Content.Server.Database;
using Content.Server.Administration.Notes;
using Content.Shared.Administration;
using Content.Shared.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using NUnit.Framework;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Network;

namespace Content.Tests.Server;

[TestFixture]
public sealed class PermanentBanDatabaseTest
{
    [Test]
    public async Task OnlyUnpardonedPermanentAccountBansAreListed()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        var database = new ServerDbSqlite(() => options, true, Mock.Of<IConfigurationManager>(), true, Mock.Of<ISawmill>());
        var player = new NetUserId(Guid.NewGuid());
        var other = new NetUserId(Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;
        await database.UpdatePlayerRecord(player, "Player", IPAddress.Loopback, null);
        await database.UpdatePlayerRecord(other, "Other", IPAddress.Loopback, null);

        ServerBanDef Ban(NetUserId? user, DateTimeOffset? expires = null) => new(null, user,
            (IPAddress.Loopback, 32), null, now, expires, null, TimeSpan.Zero, "test", NoteSeverity.High, null, null);

        var first = await database.AddServerBanAsync(Ban(player));
        var second = await database.AddServerBanAsync(Ban(player));
        await database.AddServerBanAsync(Ban(other, now.AddHours(1)));
        await database.AddServerBanAsync(Ban(null));
        await database.AddServerRoleBanAsync(new ServerRoleBanDef(null, other, null, null, now,
            null, null, TimeSpan.Zero, "test", NoteSeverity.High, null, null, "Job:Captain"));

        Assert.That(await database.GetActivePermanentBanUsersAsync(), Is.EqualTo(new[] { player.UserId }));
        Assert.ThrowsAsync<ArgumentException>(() => database.AddServerUnbanAsync(new ServerUnbanDef(first, null, now, "  ")));
        await database.AddServerUnbanAsync(new ServerUnbanDef(first, null, now, "appeal"));
        Assert.That(await database.GetActivePermanentBanUsersAsync(), Is.EqualTo(new[] { player.UserId }));
        await database.AddServerUnbanAsync(new ServerUnbanDef(second, null, now, "correction"));
        Assert.That(await database.GetActivePermanentBanUsersAsync(), Is.Empty);
    }

    [Test]
    public void PostgresUnbanMigrationOnlyAddsNullableColumns()
    {
        using var db = new PostgresServerDbContext(new DbContextOptionsBuilder<PostgresServerDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused").Options);
        Assert.That(db.Database.HasPendingModelChanges(), Is.False);
        var sql = db.GetService<IMigrator>().GenerateScript("20261222100000_SafetyDepositMedia", "20261230143000_UnbanReasons");
        Assert.That(sql, Does.Contain("ALTER TABLE server_unban ADD reason text;"));
        Assert.That(sql, Does.Contain("ALTER TABLE server_role_unban ADD reason text;"));
        Assert.That(sql, Does.Not.Contain("DROP TABLE"));
    }

    [Test]
    public async Task LegacyUnbansRemainReadableAfterUpgrade()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        await using var context = new SqliteServerDbContext(options);
        Assert.That(context.Database.HasPendingModelChanges(), Is.False);
        await context.GetService<IMigrator>().MigrateAsync("20261222100000_SafetyDepositMedia");
        var uid = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var ban = new ServerBan { PlayerUserId = uid, BanTime = now, Reason = "old server" };
        var role = new ServerRoleBan { PlayerUserId = uid, BanTime = now, Reason = "old job", RoleId = "Job:Captain" };
        context.Ban.Add(ban);
        context.RoleBan.Add(role);
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlAsync($"INSERT INTO server_unban (ban_id, unban_time) VALUES ({ban.Id}, {now})");
        await context.Database.ExecuteSqlAsync($"INSERT INTO server_role_unban (ban_id, unban_time) VALUES ({role.Id}, {now})");
        await context.Database.MigrateAsync();
        var db = new ServerDbSqlite(() => options, true, Mock.Of<IConfigurationManager>(), true, Mock.Of<ISawmill>());
        var oldBan = await db.GetServerBanAsync(ban.Id);
        var oldRole = await db.GetServerRoleBanAsync(role.Id);
        Assert.That(oldBan!.Unban!.Reason, Is.Null);
        Assert.That(oldRole!.Unban!.Reason, Is.Null);
        Assert.That(oldBan.Reason, Is.EqualTo("old server"));
        Assert.That(oldRole.Reason, Is.EqualTo("old job"));
    }

    [Test]
    public void UnbanReasonBounds()
    {
        Assert.That(UnbanReason.IsValid(null), Is.False);
        Assert.That(UnbanReason.IsValid("  \t "), Is.False);
        Assert.That(UnbanReason.IsValid(" x "), Is.True);
        Assert.That(UnbanReason.IsValid(new string('a', 1999) + "🙂"), Is.True);
        Assert.That(UnbanReason.IsValid(new string('a', 2001)), Is.False);
        Assert.That(UnbanReason.IsValid("x\0"), Is.False);
    }

    [Test]
    public async Task UnbanHistorySeparatesRoleDecisionsAndHidesReasonsFromPlayers()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        var db = new ServerDbSqlite(() => options, true, Mock.Of<IConfigurationManager>(), true, Mock.Of<ISawmill>());
        var player = new NetUserId(Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;
        await db.UpdatePlayerRecord(player, "Player", IPAddress.Loopback, null);
        foreach (var role in new[] { "Job:Captain", "Chat:OOC", "Job:Passenger" })
        {
            var ban = await db.AddServerRoleBanAsync(new ServerRoleBanDef(null, player, null, null, now,
                null, null, TimeSpan.Zero, "original", NoteSeverity.High, player, null, role));
            if (role != "Job:Captain")
                await db.AddServerRoleUnbanAsync(new ServerRoleUnbanDef(ban.Id!.Value, player, now, "  " + role + "  "));
        }

        var admin = (await db.GetAllAdminRemarks(player.UserId)).OfType<ServerRoleBanNoteRecord>().ToList();
        Assert.That(admin, Has.Count.EqualTo(3));
        Assert.That(admin.Where(n => n.UnbanTime != null).Select(n => n.ToShared(includeUnbanReason: true).UnbanReason),
            Is.EquivalentTo(new[] { "Chat:OOC", "Job:Passenger" }));
        var visible = await db.GetVisibleAdminRemarks(player.UserId);
        Assert.That(visible.OfType<ServerRoleBanNoteRecord>().Select(n => n.UnbanReason), Is.All.Null);
        Assert.That(admin.Where(n => n.UnbanTime != null).Select(n => n.ToShared().UnbanReason), Is.All.Null);
        var roles = await db.GetServerRoleBansAsync(null, player, null, null, true);
        foreach (var ban in roles.Where(b => b.Unban != null))
        {
            Assert.That(ban.Unban!.BanId, Is.EqualTo(ban.Id));
            Assert.That(ban.Unban.Reason, Is.EqualTo(ban.Role));
        }
    }

    [Test]
    public void ReverseLinkLookupUsesTheCurrentDiscordAccount()
    {
        const string discordId = "123456789012345678";
        using var store = new DiscordLinkStore(":memory:");
        var canonical = store.EnrollLauncher(discordId).Uid;
        var official = Guid.NewGuid();
        var code = store.IssueMerge(official, "Official");
        var plan = store.PrepareMerge(discordId, code);
        store.CompleteMerge(discordId, code, plan);

        Assert.That(store.FindDiscordId(canonical), Is.EqualTo(discordId));
        Assert.That(store.FindDiscordId(official), Is.EqualTo(discordId));
        Assert.That(store.AhelpUserIds(discordId), Is.EquivalentTo(new[] { canonical, official }));
        store.Unlink(discordId, canonical);
        Assert.That(store.FindDiscordId(official), Is.Null);
        Assert.That(store.AhelpUserIds(discordId), Is.Empty);
    }
}
