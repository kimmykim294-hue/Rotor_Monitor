using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

public partial class UnifyMachineStatusStatistics : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Rename in place: retain every existing calibration event and its identity.
        migrationBuilder.RenameTable(name: "calibration_request_events", newName: "machine_status_events");
        migrationBuilder.DropPrimaryKey(name: "PK_calibration_request_events", table: "machine_status_events");
        migrationBuilder.AddPrimaryKey(name: "PK_machine_status_events", table: "machine_status_events", column: "Id");
        migrationBuilder.DropIndex(name: "IX_calibration_request_events_MachineId_OccurredAt", table: "machine_status_events");
        migrationBuilder.AddColumn<string>(name: "Status", table: "machine_status_events",
            type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "CALCULATE");
        migrationBuilder.CreateIndex(name: "IX_machine_status_events_MachineId_Status_OccurredAt",
            table: "machine_status_events", columns: new[] { "MachineId", "Status", "OccurredAt" }, unique: true);
        migrationBuilder.AddColumn<long>(name: "AlarmCount", table: "machines", type: "bigint", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<long>(name: "MaintenanceCount", table: "machines", type: "bigint", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<DateTimeOffset>(name: "LastAlarmAt", table: "machines", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>(name: "LastMaintenanceAt", table: "machines", type: "timestamp with time zone", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Automatic downgrade would discard Alarm/Maintenance history. Restore a pre-upgrade backup or use a reviewed forward migration.");
}
