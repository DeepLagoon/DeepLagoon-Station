using System.Linq;
using Content.Server.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NUnit.Framework;

namespace Content.Tests._DeepLagoon;

[TestFixture]
public sealed class EconomyPrefixIndexTests
{
    [Test]
    public void PostgresMigrationBuildsPrefixIndexWithoutBlockingWrites()
    {
        using var db = new PostgresServerDbContext(new DbContextOptionsBuilder<PostgresServerDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused").Options);
        Assert.That(db.Database.HasPendingModelChanges(), Is.False);
        var migration = "20261128010000_LagoonEconomyPrefixIndex";
        var previous = db.Database.GetMigrations().TakeWhile(id => id != migration).Last();
        var sql = db.GetService<IMigrator>().GenerateScript(previous, migration);
        Assert.Multiple(() =>
        {
            Assert.That(sql, Does.Contain("CREATE INDEX CONCURRENTLY ix_lagoon_economy_records_id_prefix"));
            Assert.That(sql, Does.Contain("lagoon_economy_records_id varchar_pattern_ops"));
            Assert.That(sql, Does.Not.Contain("ALTER TABLE"));
            Assert.That(sql, Does.Not.Contain("DELETE FROM"));
        });
        var rollback = db.GetService<IMigrator>().GenerateScript(migration, previous);
        Assert.That(rollback, Does.Contain("DROP INDEX CONCURRENTLY ix_lagoon_economy_records_id_prefix"));
    }
}
