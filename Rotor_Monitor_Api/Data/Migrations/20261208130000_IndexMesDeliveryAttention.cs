using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261208130000_IndexMesDeliveryAttention")]
public sealed class IndexMesDeliveryAttention : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE INDEX ix_mes_delivery_attention ON mes_delivery(updated_at DESC,result_id DESC)
            WHERE state IN (5,6,10,11);
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP INDEX ix_mes_delivery_attention;");
}
