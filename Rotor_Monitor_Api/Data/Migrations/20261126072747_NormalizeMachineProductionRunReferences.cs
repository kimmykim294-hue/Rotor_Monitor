using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineProductionRunReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineId_EndedAt",
                table: "machine_production_runs");

            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineId_StartedAt",
                table: "machine_production_runs");

            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineRefId_WorkOrderRefId_Started~",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "CurrentOperatorId",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "machine_production_runs");

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineRefId_ProcessType_EndedAt",
                table: "machine_production_runs",
                columns: new[] { "MachineRefId", "ProcessType", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineRefId_ProcessType_StartedAt",
                table: "machine_production_runs",
                columns: new[] { "MachineRefId", "ProcessType", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineRefId_WorkOrderRefId_Process~",
                table: "machine_production_runs",
                columns: new[] { "MachineRefId", "WorkOrderRefId", "ProcessType", "StartedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineRefId_ProcessType_EndedAt",
                table: "machine_production_runs");

            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineRefId_ProcessType_StartedAt",
                table: "machine_production_runs");

            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineRefId_WorkOrderRefId_Process~",
                table: "machine_production_runs");

            migrationBuilder.AddColumn<string>(
                name: "CurrentOperatorId",
                table: "machine_production_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "machine_production_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAt",
                table: "machine_production_runs",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "machine_production_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql(
                """
                UPDATE machine_production_runs AS run
                SET "MachineId" = (SELECT machine."MachineId"
                                   FROM machines AS machine
                                   WHERE machine."Id" = run."MachineRefId"),
                    "WorkOrder" = (SELECT work_order."WorkOrderNumber"
                                   FROM work_orders AS work_order
                                   WHERE work_order."Id" = run."WorkOrderRefId"),
                    "CurrentOperatorId" = (SELECT operator."OperatorId"
                                           FROM machine_production_run_operators AS operator
                                           WHERE operator."MachineProductionRunId" = run."Id"
                                           ORDER BY operator."LastSeenAt" DESC, operator."Id" DESC
                                           LIMIT 1),
                    "UpdatedAt" = run."LastResultAt";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineId_EndedAt",
                table: "machine_production_runs",
                columns: new[] { "MachineId", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineId_StartedAt",
                table: "machine_production_runs",
                columns: new[] { "MachineId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineRefId_WorkOrderRefId_Started~",
                table: "machine_production_runs",
                columns: new[] { "MachineRefId", "WorkOrderRefId", "StartedAt" });
        }
    }
}
