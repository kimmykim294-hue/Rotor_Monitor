using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219210000_DatabaseMesDispatch")]
public sealed class DatabaseMesDispatch : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        -- Existing attempts may already have reached MES. Never grant their first slot again.
        ALTER TABLE mes_wo_attempt ADD COLUMN dispatch_position integer NOT NULL DEFAULT 1;
        ALTER TABLE mes_wo_attempt ALTER COLUMN dispatch_position SET DEFAULT 0;
        -- Keep the old cleanup inventory frozen for reconciliation and rollback.
        ALTER TABLE mes_delivery DISABLE TRIGGER mes_schedule_receipt;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE mes_delivery ENABLE TRIGGER mes_schedule_receipt;
        ALTER TABLE mes_wo_attempt DROP COLUMN dispatch_position;
        """);
}
