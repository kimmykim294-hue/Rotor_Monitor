using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261116090000_ExcludeInvalidCycleTimeSamples")]
public sealed class ExcludeInvalidCycleTimeSamples : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        WITH repaired AS (
            SELECT h."Id",
                   COALESCE(SUM(e."CycleTimeSeconds")
                       FILTER (WHERE e."CycleTimeSeconds" >= 0), 0) AS valid_total,
                   COUNT(*) FILTER (WHERE e."CycleTimeSeconds" >= 0) AS valid_samples
            FROM production_hourly_summaries h
            JOIN production_result_events e
              ON e."ResultAt" >= h."BucketStart"
             AND e."ResultAt" < h."BucketStart" + INTERVAL '1 hour'
             AND e."MachineId" = h."MachineId"
             AND e."WorkOrder" = h."WorkOrder"
             AND e."ProcessType" = h."ProcessType"
             AND e."OperationCode" = h."OperationCode"
             AND e."Disposition" = 'PRODUCTION'
            GROUP BY h."Id"
            HAVING BOOL_OR(e."CycleTimeSeconds" < 0)
        )
        UPDATE production_hourly_summaries h
           SET "CycleTimeTotalSeconds" = r.valid_total,
               "CycleTimeSamples" = r.valid_samples,
               "UpdatedAt" = CURRENT_TIMESTAMP
          FROM repaired r
         WHERE h."Id" = r."Id";
        """);

    // This is a corrective data migration. Reintroducing invalid samples would
    // require fabricating aggregates and is intentionally unsupported.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
