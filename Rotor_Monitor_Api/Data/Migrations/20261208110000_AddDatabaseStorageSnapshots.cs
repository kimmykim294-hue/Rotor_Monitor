using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261208110000_AddDatabaseStorageSnapshots")]
public sealed class AddDatabaseStorageSnapshots : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE database_storage_snapshots (
            captured_hour timestamptz PRIMARY KEY,
            database_bytes bigint NOT NULL CHECK (database_bytes >= 0),
            table_bytes bigint NOT NULL CHECK (table_bytes >= 0),
            index_bytes bigint NOT NULL CHECK (index_bytes >= 0),
            estimated_rows bigint NOT NULL CHECK (estimated_rows >= 0)
        );
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE database_storage_snapshots;");
}
