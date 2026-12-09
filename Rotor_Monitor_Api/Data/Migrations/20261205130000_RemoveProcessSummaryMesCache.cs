using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205130000_RemoveProcessSummaryMesCache")]
public sealed class RemoveProcessSummaryMesCache : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE work_order_process_summaries
            DROP COLUMN "MesGroupName", DROP COLUMN "MesPassQty",
            DROP COLUMN "MesSyncedAt", DROP COLUMN "MesSyncError";
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE work_order_process_summaries
            ADD COLUMN "MesGroupName" varchar(100), ADD COLUMN "MesPassQty" integer,
            ADD COLUMN "MesSyncedAt" timestamptz, ADD COLUMN "MesSyncError" varchar(1000);
        """);
}
