using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScopeWorkOrderRetentionByProcess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAt",
                table: "work_order_process_summaries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PurgeAfter",
                table: "work_order_process_summaries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "work_order_process_summaries",
                type: "text",
                nullable: false,
                defaultValue: "ACTIVE");

            migrationBuilder.Sql("""
                UPDATE work_order_process_summaries AS p
                SET "Status" = w."Status", "CompletedAt" = w."CompletedAt",
                    "PurgeAfter" = w."PurgeAfter"
                FROM work_orders AS w
                WHERE p."WorkOrder" = w."WorkOrderNumber"
                  AND p."ProcessType" = 'ACTIVE_BALANCE'
                  AND w."Status" IN ('COMPLETED', 'ARCHIVED');
                """);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_Status_PurgeAfter",
                table: "work_order_process_summaries",
                columns: new[] { "Status", "PurgeAfter" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_work_order_process_summaries_Status_PurgeAfter",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "CompletedAt",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "PurgeAfter",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "work_order_process_summaries");
        }
    }
}
