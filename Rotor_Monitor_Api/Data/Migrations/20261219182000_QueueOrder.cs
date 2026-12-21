using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219182000_QueueOrder")]
public sealed class QueueOrder : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_mes_delivery_queue_order
        ON mes_delivery(received_at,result_id) WHERE state IN (1,2,3,4,7)
        """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migration) => migration.Sql(
        "DROP INDEX CONCURRENTLY IF EXISTS ix_mes_delivery_queue_order", suppressTransaction: true);
}
