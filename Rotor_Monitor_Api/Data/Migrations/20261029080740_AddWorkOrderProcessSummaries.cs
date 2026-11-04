using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkOrderProcessSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "work_order_process_summaries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    ProcessType = table.Column<string>(type: "text", nullable: false),
                    OperationCode = table.Column<string>(type: "text", nullable: false),
                    CurrentPassQty = table.Column<int>(type: "integer", nullable: false),
                    CurrentFailQty = table.Column<int>(type: "integer", nullable: false),
                    PassAttemptQty = table.Column<int>(type: "integer", nullable: false),
                    FailAttemptQty = table.Column<int>(type: "integer", nullable: false),
                    FirstResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_order_process_summaries", x => x.Id);
                });

            migrationBuilder.Sql("""
                INSERT INTO work_order_process_summaries
                    ("WorkOrder", "ProcessType", "OperationCode", "CurrentPassQty", "CurrentFailQty",
                     "PassAttemptQty", "FailAttemptQty", "FirstResultAt", "LastResultAt", "UpdatedAt")
                SELECT e."WorkOrder", e."ProcessType", e."OperationCode",
                    (SELECT count(*)::int FROM serial_latest_results l WHERE l."WorkOrder"=e."WorkOrder"
                        AND l."ProcessType"=e."ProcessType" AND l."OperationCode"=e."OperationCode" AND l."Result"='PASS'),
                    (SELECT count(*)::int FROM serial_latest_results l WHERE l."WorkOrder"=e."WorkOrder"
                        AND l."ProcessType"=e."ProcessType" AND l."OperationCode"=e."OperationCode" AND l."Result"='FAIL'),
                    count(*) FILTER (WHERE e."Result"='PASS')::int,
                    count(*) FILTER (WHERE e."Result"='FAIL')::int,
                    min(e."ResultAt"), max(e."ResultAt"), max(e."ReceivedAt")
                FROM production_result_events e
                WHERE e."Disposition"='PRODUCTION'
                GROUP BY e."WorkOrder", e."ProcessType", e."OperationCode";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_ProcessType_LastResultAt",
                table: "work_order_process_summaries",
                columns: new[] { "ProcessType", "LastResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_WorkOrder_ProcessType_Operatio~",
                table: "work_order_process_summaries",
                columns: new[] { "WorkOrder", "ProcessType", "OperationCode" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_order_process_summaries");
        }
    }
}
