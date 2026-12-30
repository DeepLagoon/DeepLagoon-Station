using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Content.Server.Database.Migrations.Postgres;

[DbContext(typeof(PostgresServerDbContext))]
[Migration("20261230143000_UnbanReasons")]
public sealed class UnbanReasons : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("reason", "server_unban", nullable: true);
        migrationBuilder.AddColumn<string>("reason", "server_role_unban", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("reason", "server_role_unban");
        migrationBuilder.DropColumn("reason", "server_unban");
    }
}
