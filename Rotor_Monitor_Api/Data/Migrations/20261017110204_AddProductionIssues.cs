using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionIssues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Disposition",
                table: "balance_result_events",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "PRODUCTION");

            migrationBuilder.CreateTable(
                name: "production_issues",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkOrder = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActiveKey = table.Column<string>(type: "character varying(350)", maxLength: 350, nullable: true),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OccurrenceCount = table.Column<int>(type: "integer", nullable: false),
                    LastEventId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastSerialNumber = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    LastFailureCode = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LastFailureMessage = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedBy = table.Column<string>(type: "text", nullable: true),
                    VerificationStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CorrectionEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    CorrectionWorkOrder = table.Column<string>(type: "text", nullable: true),
                    CorrectionSerialNumber = table.Column<string>(type: "text", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedBy = table.Column<string>(type: "text", nullable: true),
                    ResolutionNote = table.Column<string>(type: "text", nullable: true),
                    ReopenedCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_issues", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_Disposition_ReceivedAt",
                table: "balance_result_events",
                columns: new[] { "Disposition", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_ActiveKey",
                table: "production_issues",
                column: "ActiveKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_MachineId_LastSeenAt",
                table: "production_issues",
                columns: new[] { "MachineId", "LastSeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_Status_LastSeenAt",
                table: "production_issues",
                columns: new[] { "Status", "LastSeenAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_balance_result_events_Disposition_ReceivedAt",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "Disposition",
                table: "balance_result_events");
        }
    }
}
