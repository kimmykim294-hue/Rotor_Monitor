using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineProcessChangeReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_process_changes_MachineId_ChangedAt",
                table: "machine_process_changes");

            migrationBuilder.DropIndex(
                name: "IX_machine_process_changes_MachineRefId",
                table: "machine_process_changes");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "machine_process_changes");

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_changes_MachineRefId_ChangedAt",
                table: "machine_process_changes",
                columns: new[] { "MachineRefId", "ChangedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machine_process_changes_MachineRefId_ChangedAt",
                table: "machine_process_changes");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "machine_process_changes",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql(
                """
                UPDATE machine_process_changes AS change
                SET "MachineId" = (SELECT machine."MachineId"
                                   FROM machines AS machine
                                   WHERE machine."Id" = change."MachineRefId");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_changes_MachineId_ChangedAt",
                table: "machine_process_changes",
                columns: new[] { "MachineId", "ChangedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_changes_MachineRefId",
                table: "machine_process_changes",
                column: "MachineRefId");
        }
    }
}
