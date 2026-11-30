using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

/// <summary>
/// Repairs completed work orders scheduled by deployments that still supplied
/// the retired seven-day retention setting. Retention already in progress or
/// completed is deliberately left unchanged.
/// </summary>
[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261130060000_EnforceNinetyDayCompletedWorkOrderRetention")]
public sealed class EnforceNinetyDayCompletedWorkOrderRetention : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE work_order_process_summaries
            SET "PurgeAfter" = "CompletedAt" + interval '90 days'
            WHERE "Status" = 2
              AND "CompletedAt" IS NOT NULL
              AND "DetailRetentionStartedAt" IS NULL
              AND ("PurgeAfter" IS NULL OR "PurgeAfter" < "CompletedAt" + interval '90 days');

            UPDATE work_orders
            SET "PurgeAfter" = "CompletedAt" + interval '90 days'
            WHERE "Status" = 2
              AND "CompletedAt" IS NOT NULL
              AND ("PurgeAfter" IS NULL OR "PurgeAfter" < "CompletedAt" + interval '90 days');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The previous seven-day dates cannot be reconstructed safely.
    }
}
