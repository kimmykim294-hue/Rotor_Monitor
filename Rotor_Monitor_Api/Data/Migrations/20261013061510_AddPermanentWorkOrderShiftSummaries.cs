using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPermanentWorkOrderShiftSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "work_order_shift_summaries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    Shift = table.Column<string>(type: "text", nullable: false),
                    PassAttempts = table.Column<int>(type: "integer", nullable: false),
                    FailAttempts = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_order_shift_summaries", x => x.Id);
                });

            migrationBuilder.Sql("""
                INSERT INTO work_order_shift_summaries
                    ("WorkOrder", "Shift", "PassAttempts", "FailAttempts", "UpdatedAt")
                SELECT "WorkOrder", "Shift",
                    COUNT(*) FILTER (WHERE "Result" = 'PASS')::integer,
                    COUNT(*) FILTER (WHERE "Result" = 'FAIL')::integer,
                    MAX("ReceivedAt")
                FROM balance_result_events
                GROUP BY "WorkOrder", "Shift";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_shift_summaries_WorkOrder",
                table: "work_order_shift_summaries",
                column: "WorkOrder");

            migrationBuilder.CreateIndex(
                name: "IX_work_order_shift_summaries_WorkOrder_Shift",
                table: "work_order_shift_summaries",
                columns: new[] { "WorkOrder", "Shift" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_order_shift_summaries");
        }
    }
}
