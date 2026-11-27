using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineActivityEventReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_MachineId_OccurredAt_Id",
                table: "machine_activity_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_MachineRefId",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "PreviousWorkOrder",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "machine_activity_events");

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_MachineRefId_OccurredAt_Id",
                table: "machine_activity_events",
                columns: new[] { "MachineRefId", "OccurredAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_MachineRefId_OccurredAt_Id",
                table: "machine_activity_events");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "machine_activity_events",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PreviousWorkOrder",
                table: "machine_activity_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "machine_activity_events",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE machine_activity_events AS activity
                SET "MachineId" = (SELECT machine."MachineId"
                                   FROM machines AS machine
                                   WHERE machine."Id" = activity."MachineRefId"),
                    "WorkOrder" = (SELECT current_order."WorkOrderNumber"
                                   FROM work_orders AS current_order
                                   WHERE current_order."Id" = activity."WorkOrderRefId"),
                    "PreviousWorkOrder" = (SELECT previous_order."WorkOrderNumber"
                                           FROM work_orders AS previous_order
                                           WHERE previous_order."Id" = activity."PreviousWorkOrderRefId");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_MachineId_OccurredAt_Id",
                table: "machine_activity_events",
                columns: new[] { "MachineId", "OccurredAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_MachineRefId",
                table: "machine_activity_events",
                column: "MachineRefId");
        }
    }
}
