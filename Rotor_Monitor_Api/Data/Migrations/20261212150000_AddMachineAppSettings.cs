using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261212150000_AddMachineAppSettings")]
public sealed class AddMachineAppSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE machine_app_settings (
            id smallint PRIMARY KEY CHECK (id = 1),
            settings jsonb NOT NULL CHECK (jsonb_typeof(settings) = 'object'),
            revision bigint NOT NULL CHECK (revision > 0),
            updated_at timestamptz NOT NULL,
            updated_by text NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE machine_app_settings;");
}
