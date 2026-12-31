using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Content.Server.Database.Migrations.Postgres;

[DbContext(typeof(PostgresServerDbContext))]
[Migration("20261231180000_AriralSpriteChoices")]
public sealed class AriralSpriteChoices : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "legacy_ariral_head", table: "profile", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<bool>(name: "legacy_ariral_body", table: "profile", type: "boolean", nullable: false, defaultValue: false);

        // Only slots already containing an Ariral at upgrade time inherit the old artwork.
        migrationBuilder.Sql("UPDATE profile SET legacy_ariral_head = TRUE, legacy_ariral_body = TRUE WHERE species = 'Ariral';");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "legacy_ariral_head", table: "profile");
        migrationBuilder.DropColumn(name: "legacy_ariral_body", table: "profile");
    }
}
