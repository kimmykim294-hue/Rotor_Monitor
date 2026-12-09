using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261209130000_ExpireUnusedPlanningSchedules")]
public sealed class ExpireUnusedPlanningSchedules : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.RenameColumn(
            name: "MesTargetDate",
            table: "planning_schedules",
            newName: "DpsStartDate");
        migration.RenameIndex(
            name: "IX_planning_schedules_MesTargetDate_LineCode",
            table: "planning_schedules",
            newName: "IX_planning_schedules_DpsStartDate_LineCode");
        migration.AddColumn<DateTimeOffset>(
            name: "ExpiredAt",
            table: "planning_schedules",
            type: "timestamp with time zone",
            nullable: true);
        migration.Sql("""
            ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
            ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
                ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','AUTH_REQUIRED',
                 'RETRY_PENDING','NEEDS_REVIEW','WORK_NOT_OPENED','EXPIRED_UNUSED'));
            CREATE INDEX "IX_planning_schedules_ExpiredAt" ON planning_schedules ("ExpiredAt");
            """);
    }

    protected override void Down(MigrationBuilder migration)
    {
        migration.Sql("""
            UPDATE planning_schedules SET "PreparationStatus"='WORK_NOT_OPENED',"ExpiredAt"=NULL
            WHERE "PreparationStatus"='EXPIRED_UNUSED';
            DROP INDEX "IX_planning_schedules_ExpiredAt";
            ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
            ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
                ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','AUTH_REQUIRED',
                 'RETRY_PENDING','NEEDS_REVIEW','WORK_NOT_OPENED'));
            """);
        migration.DropColumn(name: "ExpiredAt", table: "planning_schedules");
        migration.RenameColumn(
            name: "DpsStartDate",
            table: "planning_schedules",
            newName: "MesTargetDate");
        migration.RenameIndex(
            name: "IX_planning_schedules_DpsStartDate_LineCode",
            table: "planning_schedules",
            newName: "IX_planning_schedules_MesTargetDate_LineCode");
    }
}
