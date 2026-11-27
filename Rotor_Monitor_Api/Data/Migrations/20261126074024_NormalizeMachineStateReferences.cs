using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineStateReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM machine_states s
                        LEFT JOIN machines m ON m."Id" = s."MachineRefId"
                        LEFT JOIN work_orders w ON w."Id" = s."CurrentWorkOrderRefId"
                        WHERE m."MachineId" IS DISTINCT FROM s."MachineId"
                           OR w."WorkOrderNumber" IS DISTINCT FROM s."CurrentWorkOrder"
                    ) THEN
                        RAISE EXCEPTION 'Machine state references do not match legacy values.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropIndex(
                name: "IX_machine_states_CurrentWorkOrder_MachineId",
                table: "machine_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_states_CurrentWorkOrderRefId",
                table: "machine_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_states_MachineId",
                table: "machine_states");

            migrationBuilder.DropColumn(
                name: "CurrentWorkOrder",
                table: "machine_states");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "machine_states");

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_CurrentWorkOrderRefId_MachineRefId",
                table: "machine_states",
                columns: new[] { "CurrentWorkOrderRefId", "MachineRefId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_states_CurrentWorkOrderRefId_MachineRefId",
                table: "machine_states");

            migrationBuilder.AddColumn<string>(
                name: "CurrentWorkOrder",
                table: "machine_states",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "machine_states",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE machine_states s
                SET "MachineId" = (SELECT m."MachineId" FROM machines m WHERE m."Id" = s."MachineRefId"),
                    "CurrentWorkOrder" = (SELECT w."WorkOrderNumber" FROM work_orders w WHERE w."Id" = s."CurrentWorkOrderRefId");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_CurrentWorkOrder_MachineId",
                table: "machine_states",
                columns: new[] { "CurrentWorkOrder", "MachineId" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_CurrentWorkOrderRefId",
                table: "machine_states",
                column: "CurrentWorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_MachineId",
                table: "machine_states",
                column: "MachineId",
                unique: true);
        }
    }
}
