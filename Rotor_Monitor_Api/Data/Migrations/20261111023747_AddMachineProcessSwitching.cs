using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMachineProcessSwitching : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastProcessHeartbeatAt",
                table: "machines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessChangedAt",
                table: "machines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "machine_status_events",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "machine_production_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "machine_activity_events",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "machine_process_changes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    PreviousProcessType = table.Column<string>(type: "text", nullable: false),
                    ProcessType = table.Column<string>(type: "text", nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_process_changes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "machine_process_states",
                columns: table => new
                {
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    ProcessType = table.Column<string>(type: "text", nullable: false),
                    GroupName = table.Column<string>(type: "text", nullable: true),
                    LineName = table.Column<string>(type: "text", nullable: true),
                    StationName = table.Column<string>(type: "text", nullable: true),
                    CurrentWorkOrder = table.Column<string>(type: "text", nullable: true),
                    ProgramVersion = table.Column<string>(type: "text", nullable: true),
                    CurrentOperatorId = table.Column<string>(type: "text", nullable: true),
                    LastProductionSentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CalibrationRequestCount = table.Column<long>(type: "bigint", nullable: false),
                    AlarmCount = table.Column<long>(type: "bigint", nullable: false),
                    MaintenanceCount = table.Column<long>(type: "bigint", nullable: false),
                    LastCalibrationRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastAlarmAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastMaintenanceAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_process_states", x => new { x.MachineId, x.ProcessType });
                });

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_changes_MachineId_ChangedAt",
                table: "machine_process_changes",
                columns: new[] { "MachineId", "ChangedAt" });
            // The old API enforced one process per MAC. Preserve that known assignment
            // and counters; do not fabricate historical switch dates.
            migrationBuilder.Sql("""
                UPDATE machine_status_events e SET "ProcessType" = m."ProcessType"
                FROM machines m WHERE e."MachineId" = m."MachineId";
                UPDATE machine_activity_events e SET "ProcessType" = m."ProcessType"
                FROM machines m WHERE e."MachineId" = m."MachineId";
                UPDATE machine_production_runs e SET "ProcessType" = m."ProcessType"
                FROM machines m WHERE e."MachineId" = m."MachineId";
                UPDATE machine_activity_events a SET "ProcessType" = e."ProcessType"
                FROM production_result_events e WHERE a."SourceResultEventId" = e."EventId";

                INSERT INTO machine_process_states
                    ("MachineId", "ProcessType", "GroupName", "LineName", "StationName",
                     "CurrentWorkOrder", "ProgramVersion", "CurrentOperatorId", "LastProductionSentAt",
                     "CalibrationRequestCount", "AlarmCount", "MaintenanceCount",
                     "LastCalibrationRequestedAt", "LastAlarmAt", "LastMaintenanceAt")
                SELECT m."MachineId", m."ProcessType", m."GroupName", m."LineName", m."StationName",
                       s."CurrentWorkOrder", s."ProgramVersion", s."CurrentOperatorId", s."LastProductionSentAt",
                       m."CalibrationRequestCount", m."AlarmCount", m."MaintenanceCount",
                       m."LastCalibrationRequestedAt", m."LastAlarmAt", m."LastMaintenanceAt"
                FROM machines m LEFT JOIN machine_states s ON s."MachineId" = m."MachineId";

                INSERT INTO machine_process_states
                    ("MachineId", "ProcessType", "CalibrationRequestCount", "AlarmCount", "MaintenanceCount")
                SELECT DISTINCT "MachineId", "ProcessType", 0, 0, 0 FROM (
                    SELECT "MachineId", "ProcessType" FROM production_result_events
                    UNION SELECT "MachineId", "ProcessType" FROM production_daily_summaries
                ) history ON CONFLICT DO NOTHING;

                UPDATE machine_process_states p SET
                    "LastResultAt" = e."ResultAt",
                    "CurrentWorkOrder" = COALESCE(p."CurrentWorkOrder", e."WorkOrder"),
                    "ProgramVersion" = COALESCE(p."ProgramVersion", e."SubProgramVersion"),
                    "CurrentOperatorId" = COALESCE(p."CurrentOperatorId", e."OperatorId"),
                    "GroupName" = COALESCE(p."GroupName", e."GroupName"),
                    "LineName" = COALESCE(p."LineName", e."LineName"),
                    "StationName" = COALESCE(p."StationName", e."StationName")
                FROM (SELECT DISTINCT ON ("MachineId", "ProcessType") * FROM production_result_events
                      WHERE "Disposition" = 'PRODUCTION'
                      ORDER BY "MachineId", "ProcessType", "SentAt" DESC, "Id" DESC) e
                WHERE p."MachineId" = e."MachineId" AND p."ProcessType" = e."ProcessType";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "machine_process_changes");

            migrationBuilder.DropTable(
                name: "machine_process_states");

            migrationBuilder.DropColumn(
                name: "LastProcessHeartbeatAt",
                table: "machines");

            migrationBuilder.DropColumn(
                name: "ProcessChangedAt",
                table: "machines");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "machine_status_events");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "machine_activity_events");
        }
    }
}
