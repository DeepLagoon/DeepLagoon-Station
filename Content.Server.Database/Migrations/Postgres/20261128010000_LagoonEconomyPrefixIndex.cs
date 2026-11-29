using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Content.Server.Database.Migrations.Postgres;

[DbContext(typeof(PostgresServerDbContext))]
[Migration("20261128010000_LagoonEconomyPrefixIndex")]
public sealed class LagoonEconomyPrefixIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateIndex(
                name: "ix_lagoon_economy_records_id_prefix",
                table: "lagoon_economy_records",
                column: "lagoon_economy_records_id")
            .Annotation("Npgsql:IndexOperators", new[] { "varchar_pattern_ops" })
            .Annotation("Npgsql:CreatedConcurrently", true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP INDEX CONCURRENTLY ix_lagoon_economy_records_id_prefix;", suppressTransaction: true);
}
