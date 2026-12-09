using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261208120000_AddDatabaseTableStorageCache")]
public sealed class AddDatabaseTableStorageCache : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE database_table_storage_current (
            table_name text PRIMARY KEY,
            captured_at timestamptz NOT NULL,
            estimated_rows bigint NOT NULL CHECK (estimated_rows >= 0),
            estimated_dead_rows bigint NOT NULL CHECK (estimated_dead_rows >= 0),
            table_bytes bigint NOT NULL CHECK (table_bytes >= 0),
            index_bytes bigint NOT NULL CHECK (index_bytes >= 0),
            total_bytes bigint NOT NULL CHECK (total_bytes >= 0),
            last_autovacuum_at timestamptz,
            last_autoanalyze_at timestamptz
        );
        CREATE INDEX ix_database_table_storage_current_size
            ON database_table_storage_current(total_bytes DESC,table_name);
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE database_table_storage_current;");
}
