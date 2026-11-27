using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BackfillArchivedWorkOrderCompletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Insert-only WOs did not always receive a master completion timestamp.
            // A shared WO expires relative to its last completed process.
            migrationBuilder.Sql("""
                UPDATE work_orders w SET "CompletedAt" = s.completed,
                    "PurgeAfter" = s.completed + interval '90 days'
                FROM (
                    SELECT "WorkOrderRefId", max("CompletedAt") AS completed
                    FROM work_order_process_summaries
                    GROUP BY "WorkOrderRefId"
                    HAVING bool_and("Status"=3 AND "CompletedAt" IS NOT NULL)
                ) s
                WHERE w."Id"=s."WorkOrderRefId" AND w."Status"=3;
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
