using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddResumableRetentionPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing ARCHIVED scopes have already passed the old detail-retention worker.
            // Extending the policy cannot restore their previously deleted source records.
            migrationBuilder.AddColumn<short>(
                name: "PurgedProcessMask",
                table: "work_orders",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DetailRetentionCompletedAt",
                table: "work_order_process_summaries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DetailRetentionStartedAt",
                table: "work_order_process_summaries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_orders_Status_CompletedAt",
                table: "work_orders",
                columns: new[] { "Status", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_Status_CompletedAt",
                table: "work_order_process_summaries",
                columns: new[] { "Status", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_status_events_OccurredAt",
                table: "machine_status_events",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_changes_ChangedAt",
                table: "machine_process_changes",
                column: "ChangedAt");
            migrationBuilder.Sql("""
                UPDATE work_order_process_summaries
                SET "PurgeAfter" = "CompletedAt" + interval '90 days'
                WHERE "CompletedAt" IS NOT NULL;
                UPDATE work_orders
                SET "PurgeAfter" = "CompletedAt" + interval '90 days'
                WHERE "CompletedAt" IS NOT NULL;
                UPDATE work_order_process_summaries
                SET "DetailRetentionStartedAt" = "UpdatedAt",
                    "DetailRetentionCompletedAt" = "UpdatedAt"
                WHERE "Status" = 3;
                CREATE INDEX "IX_machine_status_spans_EndAt_retention"
                    ON machine_status_spans ("EndAt") WHERE "EndAt" IS NOT NULL;
                ALTER TABLE work_orders ADD CONSTRAINT "CK_work_orders_PurgedProcessMask"
                    CHECK ("PurgedProcessMask" BETWEEN 0 AND 3);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "IX_machine_status_spans_EndAt_retention";
                ALTER TABLE work_orders DROP CONSTRAINT "CK_work_orders_PurgedProcessMask";
                """);
            migrationBuilder.DropIndex(
                name: "IX_work_orders_Status_CompletedAt",
                table: "work_orders");

            migrationBuilder.DropIndex(
                name: "IX_work_order_process_summaries_Status_CompletedAt",
                table: "work_order_process_summaries");

            migrationBuilder.DropIndex(
                name: "IX_machine_status_events_OccurredAt",
                table: "machine_status_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_process_changes_ChangedAt",
                table: "machine_process_changes");

            migrationBuilder.DropColumn(
                name: "PurgedProcessMask",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "DetailRetentionCompletedAt",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "DetailRetentionStartedAt",
                table: "work_order_process_summaries");
        }
    }
}
