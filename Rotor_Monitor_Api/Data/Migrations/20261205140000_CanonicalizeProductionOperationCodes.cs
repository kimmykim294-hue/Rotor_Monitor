using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205140000_CanonicalizeProductionOperationCodes")]
public sealed class CanonicalizeProductionOperationCodes : Migration
{
    private static readonly string[] Tables =
    [
        "production_result_events", "serial_latest_results", "work_order_process_summaries",
        "production_hourly_summaries", "production_daily_summaries"
    ];

    protected override void Up(MigrationBuilder migration)
    {
        foreach (var table in Tables)
        {
            // Existing unique indexes stop migration if another database has genuinely separate operations.
            migration.Sql($"""
                UPDATE {table} SET "OperationCode" =
                    CASE "ProcessType" WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END
                WHERE "ProcessType" IN (1,2) AND "OperationCode" IS DISTINCT FROM
                    CASE "ProcessType" WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END;
                """);
        }
    }

    protected override void Down(MigrationBuilder migration)
    {
        // Canonical values are valid on the prior schema, which also accepts other operation codes.
    }
}
