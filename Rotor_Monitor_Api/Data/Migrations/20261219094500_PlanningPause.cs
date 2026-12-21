using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219094500_PlanningPause")]
public sealed class PlanningPause : Migration
{
    protected override void Up(MigrationBuilder migration) => SetStatuses(migration, true);

    protected override void Down(MigrationBuilder migration)
    {
        migration.Sql("""
            UPDATE planning_schedules SET "Flag"=0 WHERE "Flag"=4;
            UPDATE planning_schedules SET "PreparationStatus"='DISCOVERED' WHERE "PreparationStatus"='PAUSED';
            """);
        SetStatuses(migration, false);
    }

    private static void SetStatuses(MigrationBuilder migration, bool paused)
    {
        var extra = paused ? ",'PAUSED'" : "";
        migration.Sql($"""
            ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
            ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status
                CHECK ("PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING',
                    'READY','OVERDUE_WAITING','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW',
                    'WORK_NOT_OPENED','EXPIRED_UNUSED','CLOSED'{extra}));
            """);
    }
}
