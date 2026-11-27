using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MoveMachineProductionContextToProcessState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO machine_process_states
                    ("MachineRefId","ProcessType","GroupName","LineName","StationName",
                     "CalibrationRequestCount","AlarmCount","MaintenanceCount")
                SELECT "Id","ProcessType",NULLIF(btrim("GroupName"),''),
                    NULLIF(btrim("LineName"),''),NULLIF(btrim("StationName"),''),0,0,0
                FROM machines
                WHERE NULLIF(btrim("GroupName"),'') IS NOT NULL
                   OR NULLIF(btrim("LineName"),'') IS NOT NULL
                   OR NULLIF(btrim("StationName"),'') IS NOT NULL
                ON CONFLICT ("MachineRefId","ProcessType") DO UPDATE
                SET "GroupName" = COALESCE(NULLIF(btrim(machine_process_states."GroupName"),''), EXCLUDED."GroupName"),
                    "LineName" = COALESCE(NULLIF(btrim(machine_process_states."LineName"),''), EXCLUDED."LineName"),
                    "StationName" = COALESCE(NULLIF(btrim(machine_process_states."StationName"),''), EXCLUDED."StationName");
                """);
            migrationBuilder.DropIndex(
                name: "IX_machines_IsActive_GroupName_LineName",
                table: "machines");

            migrationBuilder.DropColumn(
                name: "GroupName",
                table: "machines");

            migrationBuilder.DropColumn(
                name: "LineName",
                table: "machines");

            migrationBuilder.DropColumn(
                name: "StationName",
                table: "machines");

            migrationBuilder.CreateIndex(
                name: "IX_machines_IsActive_ProcessType",
                table: "machines",
                columns: new[] { "IsActive", "ProcessType" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_machines_IsActive_ProcessType",
                table: "machines");

            migrationBuilder.AddColumn<string>(
                name: "GroupName",
                table: "machines",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LineName",
                table: "machines",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StationName",
                table: "machines",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE machines m
                SET "GroupName" = p."GroupName", "LineName" = p."LineName", "StationName" = p."StationName"
                FROM machine_process_states p
                WHERE p."MachineRefId" = m."Id" AND p."ProcessType" = m."ProcessType";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machines_IsActive_GroupName_LineName",
                table: "machines",
                columns: new[] { "IsActive", "GroupName", "LineName" });
        }
    }
}
