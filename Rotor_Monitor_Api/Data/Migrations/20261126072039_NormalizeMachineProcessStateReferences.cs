using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineProcessStateReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_machine_process_states",
                table: "machine_process_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_process_states_MachineRefId_ProcessType",
                table: "machine_process_states");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "machine_process_states");

            migrationBuilder.DropColumn(
                name: "CurrentWorkOrder",
                table: "machine_process_states");

            migrationBuilder.AddPrimaryKey(
                name: "PK_machine_process_states",
                table: "machine_process_states",
                columns: new[] { "MachineRefId", "ProcessType" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_machine_process_states",
                table: "machine_process_states");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "machine_process_states",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CurrentWorkOrder",
                table: "machine_process_states",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE machine_process_states AS state
                SET "MachineId" = (SELECT machine."MachineId"
                                   FROM machines AS machine
                                   WHERE machine."Id" = state."MachineRefId"),
                    "CurrentWorkOrder" = (SELECT work_order."WorkOrderNumber"
                                          FROM work_orders AS work_order
                                          WHERE work_order."Id" = state."CurrentWorkOrderRefId");
                """);

            migrationBuilder.AddPrimaryKey(
                name: "PK_machine_process_states",
                table: "machine_process_states",
                columns: new[] { "MachineId", "ProcessType" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_states_MachineRefId_ProcessType",
                table: "machine_process_states",
                columns: new[] { "MachineRefId", "ProcessType" });
        }
    }
}
