using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261217150000_OpenOrderReceipts")]
public sealed class OpenOrderReceipts : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_production_order_receipt
        ON production_result_events ("WorkOrderRefId", "ProcessType", "ReceivedAt" DESC)
        WHERE "Disposition" = 1;
        """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS ix_production_order_receipt;
        """, suppressTransaction: true);
}
